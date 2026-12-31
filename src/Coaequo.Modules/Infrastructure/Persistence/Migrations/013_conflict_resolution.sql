-- S02-T03: isolated review evidence, never an execution/approval/link authority.
CREATE TABLE review.conflict_case (
 tenant_id uuid NOT NULL REFERENCES access.tenant(id), id uuid NOT NULL,
 namespace_id uuid NOT NULL, target_connection_id uuid NOT NULL,
 entity_kind text NOT NULL CHECK(entity_kind IN ('learner','course','enrollment')),
 conflict_key text NOT NULL CHECK(conflict_key ~ '^[0-9a-f]{64}$'),
 reason_code text NOT NULL CHECK(reason_code IN ('learner_name_conflict','similarity_requires_review','duplicate_content_conflict',
  'mandatory_progress_disagrees_or_unproven','authority_versions_incomparable_or_not_newer')),
 risk text NOT NULL CHECK(risk IN ('Review','High')), state text NOT NULL CHECK(state IN ('Open','Held','Resolved')),
 version bigint NOT NULL CHECK(version>0), current_generation_id uuid NOT NULL,
 PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,namespace_id,entity_kind,conflict_key),
 FOREIGN KEY(tenant_id,target_connection_id) REFERENCES sources.system_connection(tenant_id,id)
);
CREATE TABLE review.conflict_generation (
 tenant_id uuid NOT NULL, case_id uuid NOT NULL, id uuid NOT NULL,
 opened_case_version bigint NOT NULL CHECK(opened_case_version>0),
 policy_revision_id uuid NOT NULL, policy_revision bigint NOT NULL,
 policy_digest text NOT NULL CHECK(policy_digest ~ '^[0-9a-f]{64}$'),
 evidence_digest text NOT NULL CHECK(evidence_digest ~ '^[0-9a-f]{64}$'),
 can_keep_separate bool NOT NULL, evidence_count int NOT NULL CHECK(evidence_count BETWEEN 2 AND 20),
 PRIMARY KEY(tenant_id,case_id,id), UNIQUE(tenant_id,case_id,opened_case_version),
 FOREIGN KEY(tenant_id,case_id) REFERENCES review.conflict_case(tenant_id,id),
 FOREIGN KEY(tenant_id,policy_revision,policy_revision_id)
  REFERENCES review.business_policy_revision(tenant_id,revision,id)
);
ALTER TABLE review.conflict_case ADD FOREIGN KEY(tenant_id,id,current_generation_id)
 REFERENCES review.conflict_generation(tenant_id,case_id,id) DEFERRABLE INITIALLY DEFERRED;
CREATE TABLE review.conflict_evidence (
 tenant_id uuid NOT NULL, case_id uuid NOT NULL, generation_id uuid NOT NULL, id uuid NOT NULL,
 kind text NOT NULL CHECK(kind IN ('SourceRecord','TargetExportRecord')),
 entity_kind text NOT NULL CHECK(entity_kind IN ('learner','course','enrollment')),
 source_system text NOT NULL CHECK(source_system IN ('LegacyTms','LegacyLms','TargetExport')),
 source_connection_id uuid NOT NULL, snapshot_id uuid NOT NULL, row_number bigint NOT NULL CHECK(row_number>1),
 snapshot_hash text NOT NULL CHECK(snapshot_hash ~ '^[0-9a-f]{64}$'),
 snapshot_revision bigint NOT NULL CHECK(snapshot_revision>0),
 record_hash text NOT NULL CHECK(record_hash ~ '^[0-9a-f]{64}$'), source_version bigint,
 natural_identity text,
 PRIMARY KEY(tenant_id,case_id,generation_id,id), UNIQUE(tenant_id,case_id,generation_id,snapshot_id,row_number),
 FOREIGN KEY(tenant_id,case_id,generation_id) REFERENCES review.conflict_generation(tenant_id,case_id,id),
 FOREIGN KEY(tenant_id,source_connection_id) REFERENCES sources.system_connection(tenant_id,id),
 FOREIGN KEY(tenant_id,snapshot_id,row_number) REFERENCES sources.source_record(tenant_id,snapshot_id,row_number),
 CHECK((kind='TargetExportRecord')=(source_system='TargetExport'))
);
CREATE TABLE review.conflict_resolution (
 tenant_id uuid NOT NULL, case_id uuid NOT NULL, generation_id uuid NOT NULL, id uuid NOT NULL,
 actor_id uuid NOT NULL, expected_case_version bigint NOT NULL CHECK(expected_case_version>0),
 case_version bigint NOT NULL CHECK(case_version=expected_case_version+1),
 action text NOT NULL CHECK(action IN ('Hold','KeepSeparate')),
 reason text NOT NULL CHECK(length(reason) BETWEEN 1 AND 256 AND reason=btrim(reason) AND reason !~ '[[:cntrl:]]'),
 decided_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,case_id,expected_case_version),
 FOREIGN KEY(tenant_id,case_id,generation_id) REFERENCES review.conflict_generation(tenant_id,case_id,id)
);
CREATE INDEX conflict_queue_kind_state ON review.conflict_case(tenant_id,entity_kind,state,id DESC);
CREATE INDEX conflict_queue_cursor ON review.conflict_case(tenant_id,id DESC);
DO $fn$
DECLARE tab text;
BEGIN
 FOREACH tab IN ARRAY ARRAY['conflict_case','conflict_generation','conflict_evidence','conflict_resolution'] LOOP
  EXECUTE format('ALTER TABLE review.%I ENABLE ROW LEVEL SECURITY',tab);
  EXECUTE format('ALTER TABLE review.%I FORCE ROW LEVEL SECURITY',tab);
  EXECUTE format('CREATE POLICY conflict_scope ON review.%I TO coaequo_app USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant())',tab);
  EXECUTE format('GRANT SELECT, INSERT ON review.%I TO coaequo_app',tab);
 END LOOP;
END
$fn$;
GRANT UPDATE(state,version,current_generation_id) ON review.conflict_case TO coaequo_app;

-- Policy activation in 012 takes tenant NO KEY UPDATE and grant/account SHARE.
-- A scoped SHARE lock serializes current policy, account/tenant suspension and role revocation
-- with decision/opening without obstructing audit's tenant FK KEY SHARE.
CREATE FUNCTION review.lock_conflict_actor(requested_tenant uuid,request_actor uuid,required_role text) RETURNS boolean
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
BEGIN
 IF requested_tenant IS NULL OR requested_tenant IS DISTINCT FROM access.scoped_tenant()
  OR request_actor IS NULL OR required_role IS NULL OR required_role NOT IN ('Steward','Engineer','Auditor')
 THEN RETURN false; END IF;
 PERFORM 1 FROM access.tenant t JOIN access.membership m ON m.tenant_id=t.id
  JOIN access.account a ON a.id=m.actor_id
  WHERE t.id=requested_tenant AND t.status='Active' AND m.actor_id=request_actor AND m.enabled
    AND required_role=ANY(m.roles) AND a.status='Active'
  FOR SHARE OF t,m,a;
 RETURN FOUND AND access.actor_has_role(requested_tenant,request_actor,required_role);
END
$fn$;
REVOKE ALL ON FUNCTION review.lock_conflict_actor(uuid,uuid,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION review.lock_conflict_actor(uuid,uuid,text) TO coaequo_app;

CREATE FUNCTION review.guard_conflict_evidence() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='conflict_evidence_immutable'; END IF;
 IF (SELECT count(*) FROM review.conflict_evidence e WHERE e.tenant_id=NEW.tenant_id AND e.case_id=NEW.case_id AND e.generation_id=NEW.generation_id)>=
    (SELECT evidence_count FROM review.conflict_generation g WHERE g.tenant_id=NEW.tenant_id AND g.case_id=NEW.case_id AND g.id=NEW.generation_id) THEN
  RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='conflict_generation_closed'; END IF;
 IF NOT EXISTS(SELECT 1 FROM review.conflict_case c JOIN sources.snapshot s
    ON s.tenant_id=c.tenant_id AND s.id=NEW.snapshot_id
   JOIN sources.source_record r ON r.tenant_id=s.tenant_id AND r.snapshot_id=s.id AND r.row_number=NEW.row_number
   WHERE c.tenant_id=NEW.tenant_id AND c.id=NEW.case_id AND c.entity_kind=NEW.entity_kind
    AND s.state='Sealed' AND s.entity_kind=NEW.entity_kind AND s.source_connection_id=NEW.source_connection_id
    AND s.source_system=NEW.source_system AND s.content_hash=NEW.snapshot_hash AND s.revision=NEW.snapshot_revision
    AND r.content_hash=NEW.record_hash AND r.source_version IS NOT DISTINCT FROM NEW.source_version
    AND r.natural_identity IS NOT DISTINCT FROM NEW.natural_identity)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_evidence_provenance_invalid'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER conflict_evidence_guard BEFORE INSERT OR UPDATE OR DELETE ON review.conflict_evidence
 FOR EACH ROW EXECUTE FUNCTION review.guard_conflict_evidence();
CREATE FUNCTION review.guard_conflict_generation() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='conflict_generation_immutable'; END IF;
 IF NOT EXISTS(SELECT 1 FROM review.business_policy_revision p WHERE p.tenant_id=NEW.tenant_id
  AND p.revision=NEW.policy_revision AND p.id=NEW.policy_revision_id AND p.content_hash=NEW.policy_digest)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_policy_provenance_invalid'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER conflict_generation_guard BEFORE INSERT OR UPDATE OR DELETE ON review.conflict_generation
 FOR EACH ROW EXECUTE FUNCTION review.guard_conflict_generation();

CREATE FUNCTION review.check_conflict_generation_complete() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE actual int; distinct_ids int; nonnull_ids int;
BEGIN
 SELECT count(*)::int,count(DISTINCT natural_identity)::int,count(natural_identity)::int
  INTO actual,distinct_ids,nonnull_ids FROM review.conflict_evidence e
  WHERE e.tenant_id=NEW.tenant_id AND e.case_id=NEW.case_id AND e.generation_id=NEW.id;
 IF actual<>NEW.evidence_count OR (NEW.can_keep_separate AND
   (distinct_ids<>actual OR nonnull_ids<>actual OR NOT EXISTS(SELECT 1 FROM review.conflict_case c
    WHERE c.tenant_id=NEW.tenant_id AND c.id=NEW.case_id AND c.reason_code='similarity_requires_review' AND c.entity_kind='learner')))
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_generation_incomplete'; END IF;
 RETURN NEW;
END
$fn$;
CREATE CONSTRAINT TRIGGER conflict_generation_complete AFTER INSERT ON review.conflict_generation
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION review.check_conflict_generation_complete();
CREATE FUNCTION review.guard_conflict_case() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF TG_OP='DELETE' THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='conflict_case_immutable'; END IF;
 IF TG_OP='INSERT' THEN
  IF NEW.version<>1 OR NEW.state<>'Open' THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_case_invalid'; END IF;
  RETURN NEW;
 END IF;
 IF ROW(NEW.tenant_id,NEW.id,NEW.namespace_id,NEW.target_connection_id,NEW.entity_kind,NEW.conflict_key,NEW.reason_code,NEW.risk)
    IS DISTINCT FROM ROW(OLD.tenant_id,OLD.id,OLD.namespace_id,OLD.target_connection_id,OLD.entity_kind,OLD.conflict_key,OLD.reason_code,OLD.risk)
    OR NEW.version<>OLD.version+1 THEN
  RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='conflict_case_scope_immutable';
 END IF;
 IF NEW.current_generation_id IS DISTINCT FROM OLD.current_generation_id THEN
  IF NEW.state<>'Open' OR NOT EXISTS(SELECT 1 FROM review.conflict_generation g
    WHERE g.tenant_id=NEW.tenant_id AND g.case_id=NEW.id AND g.id=NEW.current_generation_id
      AND g.opened_case_version=NEW.version) THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_generation_invalid'; END IF;
 ELSIF NOT EXISTS(SELECT 1 FROM review.conflict_resolution r WHERE r.tenant_id=NEW.tenant_id AND r.case_id=NEW.id
      AND r.generation_id=NEW.current_generation_id AND r.expected_case_version=OLD.version AND r.case_version=NEW.version
      AND NEW.state=CASE r.action WHEN 'Hold' THEN 'Held' ELSE 'Resolved' END)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_receipt_required'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER conflict_case_guard BEFORE INSERT OR UPDATE OR DELETE ON review.conflict_case
 FOR EACH ROW EXECUTE FUNCTION review.guard_conflict_case();

CREATE FUNCTION review.guard_conflict_resolution() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE prior_state text; prior_version bigint; prior_generation uuid; allow_separate bool;
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='conflict_resolution_immutable'; END IF;
 IF NOT review.lock_conflict_actor(NEW.tenant_id,NEW.actor_id,'Steward') THEN
  RAISE EXCEPTION USING ERRCODE='42501',MESSAGE='steward_role_revoked'; END IF;
 SELECT c.state,c.version,c.current_generation_id,g.can_keep_separate INTO prior_state,prior_version,prior_generation,allow_separate
  FROM review.conflict_case c JOIN review.conflict_generation g
   ON g.tenant_id=c.tenant_id AND g.case_id=c.id AND g.id=c.current_generation_id
  JOIN review.business_policy_current p ON p.tenant_id=g.tenant_id AND p.revision=g.policy_revision AND p.revision_id=g.policy_revision_id
  WHERE c.tenant_id=NEW.tenant_id AND c.id=NEW.case_id FOR UPDATE OF c;
 IF NOT FOUND OR prior_state NOT IN ('Open','Held') OR prior_version<>NEW.expected_case_version
  OR prior_generation<>NEW.generation_id OR (NEW.action='KeepSeparate' AND NOT allow_separate)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_decision_invalid'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER conflict_resolution_guard BEFORE INSERT OR UPDATE OR DELETE ON review.conflict_resolution
 FOR EACH ROW EXECUTE FUNCTION review.guard_conflict_resolution();
CREATE FUNCTION review.apply_conflict_resolution() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 UPDATE review.conflict_case SET version=NEW.case_version,state=CASE NEW.action WHEN 'Hold' THEN 'Held' ELSE 'Resolved' END
  WHERE tenant_id=NEW.tenant_id AND id=NEW.case_id;
 INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id,reason)
  VALUES(NEW.tenant_id,uuidv7(),NEW.actor_id,'conflict.decided',NEW.case_id,NEW.reason);
 RETURN NEW;
END
$fn$;
CREATE TRIGGER conflict_resolution_apply AFTER INSERT ON review.conflict_resolution
 FOR EACH ROW EXECUTE FUNCTION review.apply_conflict_resolution();
