-- ADR0053: an immutable audit-only learner duplicate proposal. No merge, link, approval or dispatch.
-- Existing 013 history and privileges are unchanged; only extend the closed receipt/state contract.
ALTER TABLE review.conflict_resolution DROP CONSTRAINT conflict_resolution_action_check,
 ADD CONSTRAINT conflict_resolution_action_check CHECK(action IN ('Hold','KeepSeparate','MergeCandidate'));

CREATE OR REPLACE FUNCTION review.guard_conflict_case() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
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
      AND NEW.state=CASE r.action WHEN 'Hold' THEN 'Held' WHEN 'MergeCandidate' THEN 'Held' WHEN 'KeepSeparate' THEN 'Resolved' ELSE NULL END)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_receipt_required'; END IF;
 RETURN NEW;
END
$fn$;

CREATE OR REPLACE FUNCTION review.guard_conflict_resolution() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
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
 -- Audit-only proposals are allowed on current learner similarity evidence only. This is a conservative
 -- database check of immutable source references and a shared signal, not a new identity/link authority.
 IF NEW.action='MergeCandidate' AND NOT EXISTS(
   SELECT 1 FROM review.conflict_case c JOIN review.conflict_generation g
     ON g.tenant_id=c.tenant_id AND g.case_id=c.id AND g.id=c.current_generation_id
   CROSS JOIN LATERAL (
     SELECT count(*) AS refs,count(DISTINCT e.natural_identity COLLATE "C") AS identities,
       count(CASE WHEN r.payload->'usr_mail'->>'kind'='4' THEN nullif(btrim(r.payload->'usr_mail'->>'text',U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000'),'') END) AS mail_present,
       count(DISTINCT CASE WHEN r.payload->'usr_mail'->>'kind'='4' THEN translate(nullif(btrim(r.payload->'usr_mail'->>'text',U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000'),''),'ABCDEFGHIJKLMNOPQRSTUVWXYZ','abcdefghijklmnopqrstuvwxyz') COLLATE "C" END) AS mail_values,
       count(CASE WHEN r.payload->'legal_name'->>'kind'='4' THEN nullif(btrim(r.payload->'legal_name'->>'text',U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000'),'') END) AS name_present,
       count(DISTINCT CASE WHEN r.payload->'legal_name'->>'kind'='4' THEN translate(nullif(btrim(r.payload->'legal_name'->>'text',U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000'),''),'ABCDEFGHIJKLMNOPQRSTUVWXYZ','abcdefghijklmnopqrstuvwxyz') COLLATE "C" END) AS name_values
     FROM review.conflict_evidence e JOIN sources.snapshot s ON s.tenant_id=e.tenant_id AND s.id=e.snapshot_id
     JOIN sources.source_record r ON r.tenant_id=e.tenant_id AND r.snapshot_id=e.snapshot_id AND r.row_number=e.row_number
     WHERE e.tenant_id=g.tenant_id AND e.case_id=g.case_id AND e.generation_id=g.id
       AND e.kind='SourceRecord' AND e.entity_kind='learner' AND e.source_system IN ('LegacyTms','LegacyLms')
       AND s.state='Sealed' AND s.entity_kind=e.entity_kind AND s.source_system=e.source_system AND s.source_connection_id=e.source_connection_id
       AND s.content_hash=e.snapshot_hash AND s.revision=e.snapshot_revision AND r.content_hash=e.record_hash
       AND r.source_version IS NOT DISTINCT FROM e.source_version AND r.natural_identity=e.natural_identity AND r.identity_problem IS NULL
   ) q
   WHERE c.tenant_id=NEW.tenant_id AND c.id=NEW.case_id AND c.current_generation_id=NEW.generation_id
     AND c.entity_kind='learner' AND c.reason_code='similarity_requires_review' AND g.can_keep_separate
     AND q.refs=g.evidence_count AND q.identities=q.refs
     AND ((q.mail_present=q.refs AND q.mail_values=1) OR (q.name_present=q.refs AND q.name_values=1))
 ) THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='conflict_merge_candidate_invalid'; END IF;
 RETURN NEW;
END
$fn$;

CREATE OR REPLACE FUNCTION review.apply_conflict_resolution() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 UPDATE review.conflict_case SET version=NEW.case_version,state=CASE NEW.action WHEN 'Hold' THEN 'Held' WHEN 'MergeCandidate' THEN 'Held' WHEN 'KeepSeparate' THEN 'Resolved' ELSE NULL END
  WHERE tenant_id=NEW.tenant_id AND id=NEW.case_id;
 INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id,reason)
  VALUES(NEW.tenant_id,uuidv7(),NEW.actor_id,'conflict.decided',NEW.case_id,NEW.reason);
 RETURN NEW;
END
$fn$;
