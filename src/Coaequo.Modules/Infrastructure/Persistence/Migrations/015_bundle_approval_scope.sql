-- 015: T05 immutable V2 bundle approval scope, ADR0051 pre-dispatch same-scope renewal,
-- and policy-change never-sent successor transfer. No V2 dispatch, effects, attempts or links.
-- Existing review.approval remains the single decision authority; all historical V1 approvals
-- retain approval_shape = 1 and V1 migration-010 renewal behavior is untouched.
ALTER TABLE review.approval
 ADD COLUMN approval_shape int NOT NULL DEFAULT 1 CHECK(approval_shape IN (1,2)),
 ADD CONSTRAINT approval_plan_shape_fk FOREIGN KEY(tenant_id,plan_id,approval_shape)
  REFERENCES execution.migration_plan(tenant_id,id,plan_shape),
 ADD CONSTRAINT approval_scope_parent_key UNIQUE(tenant_id,plan_id,id,approval_shape,content_hash),
 ADD CONSTRAINT v2_approval_renewal_shape CHECK(approval_shape=1 OR supersedes_approval_id IS NULL
  OR (already_applied=0 AND remaining_pending>0));

ALTER TABLE execution.bundle_plan_manifest
 ADD CONSTRAINT bundle_approval_manifest_key UNIQUE(tenant_id,plan_id,plan_shape,contract,digest);
ALTER TABLE execution.bundle_item_intent
 ADD CONSTRAINT bundle_approval_intent_key UNIQUE(tenant_id,plan_id,item_id,logical_digest);
ALTER TABLE review.business_policy_revision
 ADD CONSTRAINT bundle_approval_policy_key UNIQUE(tenant_id,revision,id,content_hash);

-- Immutable approval scope bound to one V2 approval (initial or ADR0051 pre-dispatch renewal).
CREATE TABLE review.bundle_approval_scope (
 tenant_id uuid NOT NULL,plan_id uuid NOT NULL,approval_id uuid NOT NULL,
 approval_shape int NOT NULL DEFAULT 2 CHECK(approval_shape=2),
 request_plan_version bigint NOT NULL CHECK(request_plan_version>0),
 target_connection_id uuid NOT NULL,namespace_id uuid NOT NULL,
 manifest_hash text NOT NULL CHECK(manifest_hash ~ '^[0-9a-f]{64}$'),
 content_hash text NOT NULL CHECK(content_hash ~ '^[0-9a-f]{64}$'),
 plan_digest_contract text NOT NULL CHECK(plan_digest_contract='coaequo-bundle-logical-v1'),
 policy_revision_id uuid NOT NULL,policy_revision bigint NOT NULL CHECK(policy_revision>0),
 policy_digest text NOT NULL CHECK(policy_digest ~ '^[0-9a-f]{64}$'),
 scope_contract text NOT NULL CHECK(scope_contract='coaequo-bundle-approval-scope-v1'),
 scope_digest text NOT NULL CHECK(scope_digest ~ '^[0-9a-f]{64}$'),
 record_threshold int NOT NULL CHECK(record_threshold BETWEEN 1 AND 100000),
 total bigint NOT NULL CHECK(total BETWEEN 1 AND 500),
 eligible bigint NOT NULL CHECK(eligible BETWEEN 1 AND 500),
 held bigint NOT NULL CHECK(held BETWEEN 0 AND 500),
 blocked bigint NOT NULL CHECK(blocked BETWEEN 0 AND 500),
 unchanged bigint NOT NULL CHECK(unchanged BETWEEN 0 AND 500),
 duplicate bigint NOT NULL CHECK(duplicate BETWEEN 0 AND 500),
 rejected bigint NOT NULL CHECK(rejected BETWEEN 0 AND 500),
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(tenant_id,approval_id),
 UNIQUE(tenant_id,plan_id,approval_id,approval_shape),
 CHECK(total=eligible+held+blocked+unchanged+duplicate AND total+rejected<=500),
 FOREIGN KEY(tenant_id,plan_id,approval_id,approval_shape,content_hash)
  REFERENCES review.approval(tenant_id,plan_id,id,approval_shape,content_hash),
 FOREIGN KEY(tenant_id,plan_id,approval_shape,plan_digest_contract,content_hash)
  REFERENCES execution.bundle_plan_manifest(tenant_id,plan_id,plan_shape,contract,digest),
 FOREIGN KEY(tenant_id,target_connection_id) REFERENCES sources.system_connection(tenant_id,id),
 FOREIGN KEY(tenant_id,policy_revision,policy_revision_id,policy_digest)
  REFERENCES review.business_policy_revision(tenant_id,revision,id,content_hash)
);

CREATE TABLE review.bundle_approval_item (
 tenant_id uuid NOT NULL,plan_id uuid NOT NULL,approval_id uuid NOT NULL,
 approval_shape int NOT NULL DEFAULT 2 CHECK(approval_shape=2),
 item_id uuid NOT NULL,member_id uuid NOT NULL,source_row bigint NOT NULL CHECK(source_row>=2),
 entity text NOT NULL CHECK(entity IN ('learner','course','enrollment')),
 state text NOT NULL CHECK(state IN ('Pending','Held','Blocked','Unchanged','Duplicate')),
 operation text NOT NULL,selected boolean NOT NULL,
 logical_digest text CHECK(logical_digest ~ '^[0-9a-f]{64}$'),
 reason_code text CHECK(reason_code ~ '^[A-Za-z0-9_.-]{1,128}$'),
 expected_target_version bigint CHECK(expected_target_version>0),
 case_id uuid,case_version bigint,
 PRIMARY KEY(tenant_id,approval_id,item_id),
 UNIQUE(tenant_id,approval_id,member_id,source_row),
 CHECK(selected=(state='Pending')),
 CHECK((case_id IS NULL AND case_version IS NULL) OR
       (case_id IS NOT NULL AND case_version IS NOT NULL AND case_version>0)),
 CHECK(
   (state='Pending' AND operation IN ('create','update') AND logical_digest IS NOT NULL AND reason_code IS NULL
    AND (operation<>'create' OR expected_target_version IS NULL))
   OR (state='Unchanged' AND operation='unchanged' AND logical_digest IS NOT NULL AND reason_code IS NULL)
   OR (state IN ('Held','Blocked','Duplicate') AND operation='none' AND logical_digest IS NULL
       AND reason_code IS NOT NULL AND expected_target_version IS NULL)),
 FOREIGN KEY(tenant_id,plan_id,approval_id,approval_shape)
  REFERENCES review.bundle_approval_scope(tenant_id,plan_id,approval_id,approval_shape),
 FOREIGN KEY(tenant_id,plan_id,item_id,approval_shape,entity)
  REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity),
 FOREIGN KEY(tenant_id,plan_id,member_id) REFERENCES execution.plan_input_member(tenant_id,plan_id,id),
 FOREIGN KEY(tenant_id,plan_id,item_id,logical_digest)
  REFERENCES execution.bundle_item_intent(tenant_id,plan_id,item_id,logical_digest),
 FOREIGN KEY(tenant_id,case_id) REFERENCES review.conflict_case(tenant_id,id)
);

ALTER TABLE review.bundle_approval_scope ENABLE ROW LEVEL SECURITY;
ALTER TABLE review.bundle_approval_scope FORCE ROW LEVEL SECURITY;
ALTER TABLE review.bundle_approval_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE review.bundle_approval_item FORCE ROW LEVEL SECURITY;
CREATE POLICY bundle_approval_scope_policy ON review.bundle_approval_scope TO coaequo_app
 USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
CREATE POLICY bundle_approval_item_policy ON review.bundle_approval_item TO coaequo_app
 USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
GRANT SELECT,INSERT ON review.bundle_approval_scope,review.bundle_approval_item TO coaequo_app;

-- Policy-change successor transfer metadata (T05-B): immutable, unique per predecessor item,
-- idempotent per (tenant, predecessor_plan_id, request_fingerprint).
CREATE TABLE execution.bundle_plan_transfer (
 tenant_id uuid NOT NULL,id uuid NOT NULL,
 predecessor_plan_id uuid NOT NULL,successor_plan_id uuid NOT NULL,
 plan_shape int NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 request_fingerprint text NOT NULL CHECK(request_fingerprint ~ '^[0-9a-f]{64}$'),
 reason text NOT NULL CHECK(length(btrim(reason)) BETWEEN 1 AND 256),
 requested_by uuid NOT NULL,
 old_policy_revision_id uuid NOT NULL,old_policy_revision bigint NOT NULL CHECK(old_policy_revision>0),
 old_policy_digest text NOT NULL CHECK(old_policy_digest ~ '^[0-9a-f]{64}$'),
 new_policy_revision_id uuid NOT NULL,new_policy_revision bigint NOT NULL CHECK(new_policy_revision>0),
 new_policy_digest text NOT NULL CHECK(new_policy_digest ~ '^[0-9a-f]{64}$'),
 selected_count bigint NOT NULL CHECK(selected_count BETWEEN 1 AND 500),
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(tenant_id,id),
 UNIQUE(tenant_id,predecessor_plan_id,request_fingerprint),
 UNIQUE(tenant_id,successor_plan_id),
 UNIQUE(tenant_id,id,predecessor_plan_id,successor_plan_id,plan_shape),
 CHECK(predecessor_plan_id<>successor_plan_id),
 CHECK(old_policy_revision_id<>new_policy_revision_id AND new_policy_revision>old_policy_revision),
 FOREIGN KEY(tenant_id,predecessor_plan_id,plan_shape) REFERENCES execution.migration_plan(tenant_id,id,plan_shape),
 FOREIGN KEY(tenant_id,successor_plan_id,plan_shape) REFERENCES execution.migration_plan(tenant_id,id,plan_shape),
 FOREIGN KEY(tenant_id,old_policy_revision,old_policy_revision_id,old_policy_digest)
  REFERENCES review.business_policy_revision(tenant_id,revision,id,content_hash),
 FOREIGN KEY(tenant_id,new_policy_revision,new_policy_revision_id,new_policy_digest)
  REFERENCES review.business_policy_revision(tenant_id,revision,id,content_hash)
);

CREATE TABLE execution.bundle_item_transfer (
 tenant_id uuid NOT NULL,transfer_id uuid NOT NULL,
 predecessor_plan_id uuid NOT NULL,predecessor_item_id uuid NOT NULL,
 successor_plan_id uuid NOT NULL,plan_shape int NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 member_id uuid NOT NULL,source_snapshot_id uuid NOT NULL,
 source_row bigint NOT NULL CHECK(source_row>=2),
 entity text NOT NULL CHECK(entity IN ('learner','course','enrollment')),
 PRIMARY KEY(tenant_id,predecessor_item_id),
 UNIQUE(tenant_id,successor_plan_id,source_snapshot_id,source_row),
 FOREIGN KEY(tenant_id,transfer_id,predecessor_plan_id,successor_plan_id,plan_shape)
  REFERENCES execution.bundle_plan_transfer(tenant_id,id,predecessor_plan_id,successor_plan_id,plan_shape),
 FOREIGN KEY(tenant_id,predecessor_plan_id,predecessor_item_id,plan_shape,entity)
  REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity),
 FOREIGN KEY(tenant_id,predecessor_plan_id,member_id,source_snapshot_id,entity)
  REFERENCES execution.plan_input_member(tenant_id,plan_id,id,snapshot_id,entity)
);

ALTER TABLE execution.bundle_plan_transfer ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.bundle_plan_transfer FORCE ROW LEVEL SECURITY;
ALTER TABLE execution.bundle_item_transfer ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.bundle_item_transfer FORCE ROW LEVEL SECURITY;
CREATE POLICY bundle_plan_transfer_policy ON execution.bundle_plan_transfer TO coaequo_app
 USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
CREATE POLICY bundle_item_transfer_policy ON execution.bundle_item_transfer TO coaequo_app
 USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
GRANT SELECT,INSERT ON execution.bundle_plan_transfer,execution.bundle_item_transfer TO coaequo_app;

-- Nonblocking raw-role gate for Approver (mirrors try_lock_bundle_engineer from 014).
CREATE FUNCTION review.try_lock_bundle_approver(tid uuid,actor uuid) RETURNS bool
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
BEGIN
 IF tid IS NULL OR tid IS DISTINCT FROM access.scoped_tenant() OR actor IS NULL THEN RETURN false; END IF;
 PERFORM 1 FROM access.tenant t JOIN access.membership m ON m.tenant_id=t.id JOIN access.account a ON a.id=m.actor_id
 WHERE t.id=tid AND t.status='Active' AND m.actor_id=actor AND m.enabled AND 'Approver'=ANY(m.roles) AND a.status='Active'
 FOR SHARE OF t,m,a NOWAIT;
 RETURN FOUND AND access.actor_has_role(tid,actor,'Approver');
EXCEPTION WHEN lock_not_available THEN RETURN false;
END
$fn$;
REVOKE ALL ON FUNCTION review.try_lock_bundle_approver(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION review.try_lock_bundle_approver(uuid,uuid) TO coaequo_app;

CREATE FUNCTION review.guard_bundle_approval_metadata_immutable() RETURNS trigger
 LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_approval_metadata_immutable';
END
$fn$;
CREATE TRIGGER guard_bundle_approval_scope_immutable BEFORE UPDATE OR DELETE ON review.bundle_approval_scope
 FOR EACH ROW EXECUTE FUNCTION review.guard_bundle_approval_metadata_immutable();
CREATE TRIGGER guard_bundle_approval_item_immutable BEFORE UPDATE OR DELETE ON review.bundle_approval_item
 FOR EACH ROW EXECUTE FUNCTION review.guard_bundle_approval_metadata_immutable();
CREATE TRIGGER guard_bundle_plan_transfer_immutable BEFORE UPDATE OR DELETE ON execution.bundle_plan_transfer
 FOR EACH ROW EXECUTE FUNCTION review.guard_bundle_approval_metadata_immutable();
CREATE TRIGGER guard_bundle_item_transfer_immutable BEFORE UPDATE OR DELETE ON execution.bundle_item_transfer
 FOR EACH ROW EXECUTE FUNCTION review.guard_bundle_approval_metadata_immutable();

CREATE FUNCTION review.guard_bundle_approval_scope_insert() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE a review.approval%ROWTYPE; p execution.migration_plan%ROWTYPE;
BEGIN
 SELECT * INTO a FROM review.approval WHERE tenant_id=NEW.tenant_id AND id=NEW.approval_id FOR SHARE;
 SELECT * INTO p FROM execution.migration_plan WHERE tenant_id=NEW.tenant_id AND id=NEW.plan_id FOR SHARE;
 IF NOT FOUND OR a.approval_shape<>2 OR a.state<>'Pending' OR a.plan_id<>NEW.plan_id OR a.content_hash<>NEW.content_hash
    OR p.plan_shape<>2 OR p.target_connection_id<>NEW.target_connection_id OR p.namespace_id<>NEW.namespace_id
    OR p.bundle_manifest_hash<>NEW.manifest_hash OR p.content_hash<>NEW.content_hash
    OR p.business_policy_revision_id<>NEW.policy_revision_id OR p.business_policy_revision<>NEW.policy_revision
    OR p.business_policy_digest<>NEW.policy_digest
    OR p.total<>NEW.total OR p.eligible<>NEW.eligible OR p.held<>NEW.held OR p.blocked<>NEW.blocked
    OR p.unchanged<>NEW.unchanged OR p.duplicate<>NEW.duplicate OR p.rejected<>NEW.rejected THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_approval_scope_invalid';
 END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_approval_scope_insert BEFORE INSERT ON review.bundle_approval_scope
 FOR EACH ROW EXECUTE FUNCTION review.guard_bundle_approval_scope_insert();

CREATE FUNCTION review.guard_bundle_approval_item_insert() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE a review.approval%ROWTYPE;
BEGIN
 SELECT * INTO a FROM review.approval WHERE tenant_id=NEW.tenant_id AND id=NEW.approval_id FOR SHARE;
 IF NOT FOUND OR a.approval_shape<>2 OR a.state<>'Pending' OR a.plan_id<>NEW.plan_id THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_approval_item_invalid';
 END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_approval_item_insert BEFORE INSERT ON review.bundle_approval_item
 FOR EACH ROW EXECUTE FUNCTION review.guard_bundle_approval_item_insert();

-- Update plan shape constraint for 015: allow V2 AwaitingApproval/Approved/Rejected and successor parent_plan_id,
-- while keeping started_by strictly NULL (no V2 scheduling/dispatch in 015).
ALTER TABLE execution.migration_plan DROP CONSTRAINT bundle_validation_shape,
 ADD CONSTRAINT bundle_approval_shape_015 CHECK(
  (plan_shape=1 AND bundle_member_count IS NULL AND bundle_manifest_hash IS NULL AND typed_contract IS NULL
   AND typed_atomic IS NULL AND typed_parent_atomic IS NULL AND typed_keyed IS NULL AND typed_retention_seconds IS NULL
   AND typed_writable_kinds IS NULL AND validation_actor_id IS NULL AND blocked=0)
  OR (plan_shape=2 AND bundle_member_count IS NOT NULL AND bundle_member_count BETWEEN 1 AND 12
   AND bundle_manifest_hash IS NOT NULL AND bundle_manifest_hash ~ '^[0-9a-f]{64}$'
   AND typed_contract='sim-typed-v2' AND target_contract='sim-learner-v1'
   AND typed_atomic IS NOT NULL AND typed_parent_atomic IS NOT NULL AND typed_keyed IS NOT NULL
   AND typed_retention_seconds IS NOT NULL AND typed_retention_seconds>=0 AND typed_writable_kinds IS NOT NULL
   AND started_by IS NULL
   AND state IN ('Draft','Validating','Validated','AwaitingApproval','Approved','Rejected')
   AND ((state='Validating')=(validation_token IS NOT NULL)) AND ((state='Validating')=(validation_actor_id IS NOT NULL))
   AND (state IN ('Validated','AwaitingApproval','Approved','Rejected'))=(content_hash IS NOT NULL)
   AND (content_hash IS NULL OR content_hash ~ '^[0-9a-f]{64}$')
   AND (state IN ('AwaitingApproval','Approved','Rejected'))=(approval_id IS NOT NULL)
   AND total=eligible+held+blocked+unchanged+duplicate AND least(total,eligible,held,blocked,unchanged,duplicate,rejected)>=0
   AND (state IN ('Validated','AwaitingApproval','Approved','Rejected') OR (total=0 AND rejected=0))));

-- Allow Transferred state on V2 items (non-dispatchable) while keeping wire/effect/lease fields NULL.
ALTER TABLE execution.migration_item DROP CONSTRAINT item_state_by_shape,
 ADD CONSTRAINT item_state_by_shape CHECK(
 (plan_shape=1 AND state IN ('Candidate','Pending','Held','Duplicate','Unchanged','Sending','Applied','Unknown','Rejected')
  AND duplicate_of_item_id IS NULL
  AND (state NOT IN ('Pending','Sending','Applied','Unknown') OR
       (identity IS NOT NULL AND payload IS NOT NULL AND length(payload_digest)=64 AND operation IN ('create','update'))))
 OR (plan_shape=2 AND state IN ('Candidate','Pending','Held','Blocked','Duplicate','Unchanged','Transferred')
  AND payload IS NULL AND payload_digest IS NULL AND effect_id IS NULL AND sequence=0 AND lease_epoch=0
  AND lease_until IS NULL AND retry_not_before IS NULL AND target_id IS NULL AND target_version IS NULL
  AND (state NOT IN ('Pending','Transferred') OR (identity IS NOT NULL AND operation IN ('create','update')))
  AND ((state='Duplicate')=(duplicate_of_item_id IS NOT NULL))));

CREATE OR REPLACE FUNCTION execution.guard_bundle_item_014() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE actual_state text;
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.plan_shape=2 THEN
   SELECT p.state INTO actual_state FROM execution.migration_plan p WHERE p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id
     AND p.plan_shape=2 FOR SHARE;
   IF actual_state IS DISTINCT FROM 'Validating'
   THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_item_requires_validation'; END IF;
   IF NOT EXISTS(SELECT 1 FROM sources.source_record r JOIN sources.snapshot s
     ON s.tenant_id=r.tenant_id AND s.id=r.snapshot_id
     WHERE r.tenant_id=NEW.tenant_id AND r.snapshot_id=NEW.source_snapshot_id AND r.row_number=NEW.source_row
      AND s.state='Sealed' AND r.content_hash=NEW.source_hash AND r.natural_identity IS NOT DISTINCT FROM NEW.identity)
   THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_item_identity_invalid'; END IF;
  END IF;
  RETURN NEW;
 END IF;
 IF OLD.plan_shape=2 THEN
  IF TG_OP='UPDATE' AND OLD.state='Pending' AND NEW.state='Transferred'
     AND (to_jsonb(NEW)-ARRAY['state']) IS NOT DISTINCT FROM (to_jsonb(OLD)-ARRAY['state'])
     AND EXISTS(SELECT 1 FROM execution.bundle_item_transfer t
       WHERE t.tenant_id=OLD.tenant_id AND t.predecessor_plan_id=OLD.plan_id AND t.predecessor_item_id=OLD.id) THEN
    RETURN NEW;
  END IF;
  RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_item_immutable';
 END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF; RETURN NEW;
END
$fn$;

CREATE FUNCTION execution.guard_bundle_item_transfer_insert() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE pred execution.migration_plan%ROWTYPE; succ execution.migration_plan%ROWTYPE; item execution.migration_item%ROWTYPE;
BEGIN
 SELECT * INTO pred FROM execution.migration_plan WHERE tenant_id=NEW.tenant_id AND id=NEW.predecessor_plan_id FOR SHARE;
 SELECT * INTO succ FROM execution.migration_plan WHERE tenant_id=NEW.tenant_id AND id=NEW.successor_plan_id FOR SHARE;
 SELECT * INTO item FROM execution.migration_item WHERE tenant_id=NEW.tenant_id AND plan_id=NEW.predecessor_plan_id AND id=NEW.predecessor_item_id FOR SHARE;
 IF pred.plan_shape IS DISTINCT FROM 2 OR pred.state NOT IN ('Validated','AwaitingApproval','Approved')
    OR succ.plan_shape IS DISTINCT FROM 2 OR succ.state IS DISTINCT FROM 'Draft' OR succ.parent_plan_id IS DISTINCT FROM pred.id
    OR item.plan_shape IS DISTINCT FROM 2 OR item.state IS DISTINCT FROM 'Pending' OR item.effect_id IS NOT NULL OR item.sequence<>0
    OR item.input_member_id IS DISTINCT FROM NEW.member_id OR item.source_snapshot_id IS DISTINCT FROM NEW.source_snapshot_id
    OR item.source_row IS DISTINCT FROM NEW.source_row OR item.entity IS DISTINCT FROM NEW.entity
    OR EXISTS(SELECT 1 FROM execution.target_effect e WHERE e.tenant_id=NEW.tenant_id AND e.item_id=NEW.predecessor_item_id) THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_item_transfer_invalid';
 END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_item_transfer_insert BEFORE INSERT ON execution.bundle_item_transfer
 FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_item_transfer_insert();

-- Update validation completeness to account for successor plans (exact transferred rows only).
CREATE OR REPLACE FUNCTION execution.bundle_validation_complete_014(tid uuid,pid uuid,expected_digest text,
  total_count bigint,eligible_count bigint,held_count bigint,blocked_count bigint,unchanged_count bigint,duplicate_count bigint,rejected_count bigint)
RETURNS bool LANGUAGE sql STABLE SET search_path=pg_catalog AS $fn$
 SELECT EXISTS(SELECT 1 FROM execution.bundle_plan_manifest m WHERE m.tenant_id=tid AND m.plan_id=pid AND m.digest=expected_digest)
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid)=total_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Pending')=eligible_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Held')=held_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Blocked')=blocked_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Unchanged')=unchanged_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Duplicate')=duplicate_count
 AND NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Candidate')
 AND (
   (EXISTS(SELECT 1 FROM execution.migration_plan p WHERE p.tenant_id=tid AND p.id=pid AND p.parent_plan_id IS NULL)
    AND (SELECT coalesce(sum(rejected_rows),0) FROM execution.plan_input_member WHERE tenant_id=tid AND plan_id=pid AND input_role='write_input')=rejected_count
    AND NOT EXISTS(SELECT 1 FROM execution.plan_input_member m WHERE m.tenant_id=tid AND m.plan_id=pid AND m.input_role='write_input'
      AND m.accepted_rows<>(SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.input_member_id=m.id)))
   OR
   (EXISTS(SELECT 1 FROM execution.migration_plan p WHERE p.tenant_id=tid AND p.id=pid AND p.parent_plan_id IS NOT NULL)
    AND rejected_count=0
    AND (SELECT count(*) FROM execution.bundle_item_transfer t WHERE t.tenant_id=tid AND t.successor_plan_id=pid)=total_count
    AND NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid
      AND NOT EXISTS(SELECT 1 FROM execution.bundle_item_transfer t WHERE t.tenant_id=tid AND t.successor_plan_id=pid
        AND t.source_snapshot_id=i.source_snapshot_id AND t.source_row=i.source_row)))
 )
 AND NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state IN ('Pending','Unchanged')
   AND NOT EXISTS(SELECT 1 FROM execution.bundle_item_intent x WHERE x.tenant_id=tid AND x.plan_id=pid AND x.item_id=i.id))
 AND NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.entity='enrollment' AND i.state='Pending'
   AND (SELECT count(*) FROM execution.plan_dependency d JOIN execution.migration_item z
    ON z.tenant_id=d.tenant_id AND z.plan_id=d.plan_id AND z.id=d.parent_item_id
    WHERE d.tenant_id=tid AND d.plan_id=pid AND d.child_item_id=i.id AND d.state='WaitingForParent'
       AND d.reference_type='PlannedItem' AND z.state='Pending')<>2)
$fn$;

-- Replace 011 V2-blocking approval guard with 015 shape-aware guard supporting initial V2 approval
-- and ADR0051 pre-dispatch unchanged-scope renewal.
CREATE OR REPLACE FUNCTION review.guard_v2_approval_011() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE p execution.migration_plan%ROWTYPE; prior review.approval%ROWTYPE;
BEGIN
 IF TG_OP='UPDATE' AND (NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.plan_id IS DISTINCT FROM OLD.plan_id
    OR NEW.approval_shape IS DISTINCT FROM OLD.approval_shape) THEN
   RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='approval_scope_or_decision_immutable';
 END IF;
 SELECT * INTO p FROM execution.migration_plan WHERE tenant_id=NEW.tenant_id AND id=NEW.plan_id FOR SHARE;
 IF NOT FOUND THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='approval_plan_not_found';
 END IF;
 IF p.plan_shape=1 THEN
   IF NEW.approval_shape<>1 THEN
     RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='approval_shape_mismatch';
   END IF;
   RETURN NEW;
 END IF;
 -- Shape 2 (V2 bundle approval): INSERT only via this guard; decisions guarded by guard_approval_decision.
 IF TG_OP<>'INSERT' THEN RETURN NEW; END IF;
 IF NEW.approval_shape<>2 OR NEW.state<>'Pending' OR NEW.reviewer_id IS NOT NULL OR NEW.decided_at IS NOT NULL
    OR NEW.expires_at<=clock_timestamp() OR p.content_hash IS NULL OR p.content_hash IS DISTINCT FROM NEW.content_hash
    OR p.eligible<1 THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_approval_invalid';
 END IF;
 IF NEW.supersedes_approval_id IS NULL THEN
   IF p.state<>'Validated' OR p.approval_id IS NOT NULL THEN
     RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_approval_requires_validated_plan';
   END IF;
 ELSE
   -- ADR0051 Option B: pre-dispatch unchanged-scope renewal only.
   SELECT * INTO prior FROM review.approval
    WHERE tenant_id=NEW.tenant_id AND id=NEW.supersedes_approval_id AND plan_id=NEW.plan_id FOR SHARE;
   IF NOT FOUND OR prior.approval_shape<>2 OR prior.state NOT IN ('Pending','Approved')
      OR prior.expires_at>clock_timestamp() OR prior.content_hash IS DISTINCT FROM p.content_hash
      OR p.state NOT IN ('AwaitingApproval','Approved') OR p.approval_id IS DISTINCT FROM prior.id
      OR NEW.remaining_pending IS DISTINCT FROM p.eligible OR NEW.already_applied IS DISTINCT FROM 0
      OR EXISTS(SELECT 1 FROM execution.bundle_item_transfer t WHERE t.tenant_id=NEW.tenant_id AND t.predecessor_plan_id=p.id)
      OR EXISTS(SELECT 1 FROM execution.target_effect e JOIN execution.migration_item i
         ON i.tenant_id=e.tenant_id AND i.id=e.item_id WHERE i.tenant_id=NEW.tenant_id AND i.plan_id=p.id) THEN
     RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_approval_renewal_invalid';
   END IF;
 END IF;
 IF current_user='coaequo_app' THEN
   IF NOT review.try_lock_bundle_engineer(NEW.tenant_id,NEW.requester_id)
      OR NOT pg_try_advisory_xact_lock(hashtextextended('source-import:'||NEW.tenant_id::text,0))
      OR NOT execution.bundle_policy_current(NEW.tenant_id,p.business_policy_revision_id,p.business_policy_revision,p.business_policy_digest)
      OR NOT execution.bundle_inputs_current_014(NEW.tenant_id,p.id) THEN
     RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_approval_scope_not_current';
   END IF;
 END IF;
 RETURN NEW;
END
$fn$;

-- Update guard_approval_decision to freeze approval_shape and enforce V2 independence, expiry, role and currentness.
CREATE OR REPLACE FUNCTION review.guard_approval_decision() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE p execution.migration_plan%ROWTYPE;
BEGIN
 IF current_user<>'coaequo_app' THEN RETURN NEW; END IF;
 IF OLD.state<>'Pending' OR NEW.state NOT IN ('Approved','Rejected') OR NEW.reviewer_id IS NULL OR
    ROW(OLD.tenant_id,OLD.id,OLD.plan_id,OLD.approval_shape,OLD.requester_id,OLD.request_reason,OLD.content_hash,
        OLD.expires_at,OLD.created_at,OLD.supersedes_approval_id,OLD.remaining_pending,OLD.already_applied)
    IS DISTINCT FROM ROW(NEW.tenant_id,NEW.id,NEW.plan_id,NEW.approval_shape,NEW.requester_id,NEW.request_reason,NEW.content_hash,
        NEW.expires_at,NEW.created_at,NEW.supersedes_approval_id,NEW.remaining_pending,NEW.already_applied)
 THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='approval_scope_or_decision_immutable'; END IF;
 IF OLD.approval_shape=2 THEN
   SELECT * INTO p FROM execution.migration_plan WHERE tenant_id=OLD.tenant_id AND id=OLD.plan_id FOR SHARE;
   IF NOT FOUND OR p.plan_shape<>2 OR p.state<>'AwaitingApproval' OR p.approval_id IS DISTINCT FROM OLD.id
      OR OLD.expires_at<=clock_timestamp()
      OR NEW.reviewer_id=OLD.requester_id OR NEW.reviewer_id=p.created_by
      OR NOT review.try_lock_bundle_approver(OLD.tenant_id,NEW.reviewer_id)
      OR NOT pg_try_advisory_xact_lock(hashtextextended('source-import:'||OLD.tenant_id::text,0))
      OR NOT execution.bundle_policy_current(OLD.tenant_id,p.business_policy_revision_id,p.business_policy_revision,p.business_policy_digest)
      OR NOT execution.bundle_inputs_current_014(OLD.tenant_id,p.id) THEN
     RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_approval_decision_invalid';
   END IF;
 END IF;
 RETURN NEW;
END
$fn$;

-- Update guard_plan_update for 015: allow V2 Validated -> AwaitingApproval -> Approved|Rejected and ADR0051 renewal,
-- while preserving V1 branch verbatim and keeping V2 non-dispatchable (started_by IS NULL).
CREATE OR REPLACE FUNCTION execution.guard_plan_update() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF current_user<>'coaequo_app' THEN RETURN NEW; END IF;

 IF OLD.plan_shape=2 THEN
   IF ROW(NEW.tenant_id,NEW.id,NEW.created_by,NEW.plan_shape,NEW.snapshot_id,NEW.mapping_id,NEW.mapping_version,NEW.parent_plan_id,
    NEW.target_connection_id,NEW.target_namespace,NEW.namespace_id,NEW.target_contract,NEW.target_atomic,NEW.target_keyed,NEW.target_retention_seconds,
    NEW.snapshot_hash,NEW.mapping_hash,NEW.policy_version,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest,
    NEW.bundle_member_count,NEW.bundle_manifest_hash,NEW.typed_contract,NEW.typed_atomic,NEW.typed_parent_atomic,NEW.typed_keyed,
    NEW.typed_retention_seconds,NEW.typed_writable_kinds,NEW.created_at)
    IS DISTINCT FROM ROW(OLD.tenant_id,OLD.id,OLD.created_by,OLD.plan_shape,OLD.snapshot_id,OLD.mapping_id,OLD.mapping_version,OLD.parent_plan_id,
    OLD.target_connection_id,OLD.target_namespace,OLD.namespace_id,OLD.target_contract,OLD.target_atomic,OLD.target_keyed,OLD.target_retention_seconds,
    OLD.snapshot_hash,OLD.mapping_hash,OLD.policy_version,OLD.business_policy_revision_id,OLD.business_policy_revision,OLD.business_policy_digest,
    OLD.bundle_member_count,OLD.bundle_manifest_hash,OLD.typed_contract,OLD.typed_atomic,OLD.typed_parent_atomic,OLD.typed_keyed,
    OLD.typed_retention_seconds,OLD.typed_writable_kinds,OLD.created_at)
    OR NEW.version<>OLD.version+1 OR NEW.started_by IS NOT NULL OR OLD.state='Rejected'
   THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_plan_scope_immutable'; END IF;

   -- Freeze logical manifest and counts once Validated.
   IF OLD.state IN ('Validated','AwaitingApproval','Approved') AND
      ROW(NEW.content_hash,NEW.total,NEW.eligible,NEW.held,NEW.blocked,NEW.unchanged,NEW.duplicate,NEW.rejected,
          NEW.validation_token,NEW.validation_actor_id)
      IS DISTINCT FROM ROW(OLD.content_hash,OLD.total,OLD.eligible,OLD.held,OLD.blocked,OLD.unchanged,OLD.duplicate,OLD.rejected,
          OLD.validation_token,OLD.validation_actor_id)
   THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_plan_scope_immutable'; END IF;

   IF NOT (
    (OLD.state='Draft' AND NEW.state='Validating') OR
    (OLD.state='Validating' AND NEW.state='Validating' AND NEW.validation_token IS DISTINCT FROM OLD.validation_token
     AND OLD.updated_at<clock_timestamp()-interval '2 minutes') OR
    (OLD.state='Validating' AND NEW.state IN ('Draft','Validated')) OR
    (OLD.state='Validated' AND NEW.state='AwaitingApproval' AND OLD.approval_id IS NULL AND NEW.approval_id IS NOT NULL) OR
    (OLD.state='AwaitingApproval' AND NEW.state IN ('Approved','Rejected') AND NEW.approval_id=OLD.approval_id) OR
    (OLD.state IN ('AwaitingApproval','Approved') AND NEW.state='AwaitingApproval'
     AND OLD.approval_id IS NOT NULL AND NEW.approval_id IS NOT NULL AND NEW.approval_id<>OLD.approval_id)
   ) THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_state_transition_invalid'; END IF;

   IF NEW.state IN ('Validating','Validated') THEN
    IF NOT review.try_lock_bundle_engineer(NEW.tenant_id,CASE WHEN NEW.state='Validated' THEN OLD.validation_actor_id ELSE NEW.validation_actor_id END)
     OR NOT pg_try_advisory_xact_lock(hashtextextended('source-import:'||NEW.tenant_id::text,0))
     OR NOT execution.bundle_policy_current(NEW.tenant_id,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest)
     OR NOT execution.bundle_inputs_current_014(NEW.tenant_id,NEW.id)
    THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_scope_changed'; END IF;
   END IF;
   IF NEW.state='Validated' AND NOT execution.bundle_validation_complete_014(NEW.tenant_id,NEW.id,NEW.content_hash,
    NEW.total,NEW.eligible,NEW.held,NEW.blocked,NEW.unchanged,NEW.duplicate,NEW.rejected)
   THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_validation_incomplete'; END IF;
   IF NEW.state='Draft' AND EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=NEW.tenant_id AND i.plan_id=NEW.id)
   THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_partial_validation'; END IF;

   -- Initial V2 approval request transition.
   IF OLD.state='Validated' AND NEW.state='AwaitingApproval' THEN
    IF NOT EXISTS(SELECT 1 FROM review.approval a JOIN review.bundle_approval_scope s
      ON s.tenant_id=a.tenant_id AND s.approval_id=a.id
      WHERE a.tenant_id=NEW.tenant_id AND a.id=NEW.approval_id AND a.plan_id=NEW.id
        AND a.approval_shape=2 AND a.state='Pending' AND a.supersedes_approval_id IS NULL
        AND a.content_hash=OLD.content_hash)
    THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_approval_scope_required'; END IF;
   END IF;

   -- ADR0051 pre-dispatch same-scope renewal transition.
   IF OLD.state IN ('AwaitingApproval','Approved') AND NEW.state='AwaitingApproval' THEN
    IF NOT EXISTS(SELECT 1 FROM review.approval a JOIN review.bundle_approval_scope s
      ON s.tenant_id=a.tenant_id AND s.approval_id=a.id
      WHERE a.tenant_id=NEW.tenant_id AND a.id=NEW.approval_id AND a.plan_id=NEW.id
        AND a.approval_shape=2 AND a.state='Pending' AND a.supersedes_approval_id=OLD.approval_id
        AND a.content_hash=OLD.content_hash)
    THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_approval_renewal_required'; END IF;
   END IF;

   -- Decision transition must match the decided review.approval row.
   IF OLD.state='AwaitingApproval' AND NEW.state IN ('Approved','Rejected') THEN
    IF NOT EXISTS(SELECT 1 FROM review.approval a
      WHERE a.tenant_id=NEW.tenant_id AND a.id=OLD.approval_id AND a.plan_id=NEW.id
        AND a.approval_shape=2 AND a.state=NEW.state AND a.reviewer_id IS NOT NULL)
    THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_approval_decision_required'; END IF;
   END IF;

   RETURN NEW;
 END IF;

 IF ROW(NEW.tenant_id,NEW.id,NEW.created_by,NEW.snapshot_id,NEW.mapping_id,NEW.mapping_version,NEW.parent_plan_id,
        NEW.target_connection_id,NEW.target_namespace,NEW.namespace_id,NEW.target_contract,NEW.target_atomic,
        NEW.target_keyed,NEW.target_retention_seconds,NEW.snapshot_hash,NEW.mapping_hash,NEW.policy_version,NEW.created_at)
    IS DISTINCT FROM ROW(OLD.tenant_id,OLD.id,OLD.created_by,OLD.snapshot_id,OLD.mapping_id,OLD.mapping_version,OLD.parent_plan_id,
        OLD.target_connection_id,OLD.target_namespace,OLD.namespace_id,OLD.target_contract,OLD.target_atomic,
        OLD.target_keyed,OLD.target_retention_seconds,OLD.snapshot_hash,OLD.mapping_hash,OLD.policy_version,OLD.created_at) THEN
     RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='plan_identity_scope_immutable';
 END IF;
 IF OLD.state<>'Validating' AND ROW(NEW.content_hash,NEW.total,NEW.eligible,NEW.held,NEW.unchanged,NEW.duplicate,NEW.rejected)
   IS DISTINCT FROM ROW(OLD.content_hash,OLD.total,OLD.eligible,OLD.held,OLD.unchanged,OLD.duplicate,OLD.rejected) THEN
     RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='plan_approved_manifest_immutable';
 END IF;
 IF OLD.approval_id IS DISTINCT FROM NEW.approval_id AND
    NOT ((OLD.state='Validated' AND NEW.state='AwaitingApproval' AND OLD.approval_id IS NULL AND NEW.approval_id IS NOT NULL) OR
    (OLD.state='Paused' AND NEW.state='Paused' AND OLD.approval_id IS NOT NULL AND NEW.approval_id IS NOT NULL AND
        EXISTS (SELECT 1 FROM review.approval prior JOIN review.approval successor ON successor.tenant_id=prior.tenant_id AND successor.supersedes_approval_id=prior.id
           WHERE prior.tenant_id=OLD.tenant_id AND prior.id=OLD.approval_id AND prior.plan_id=OLD.id AND prior.content_hash=OLD.content_hash
             AND (prior.state='Approved' OR (prior.state='Pending' AND prior.supersedes_approval_id IS NOT NULL)) AND prior.expires_at<=clock_timestamp()
             AND successor.id=NEW.approval_id AND successor.plan_id=OLD.id AND successor.state='Pending' AND successor.content_hash=OLD.content_hash))) THEN
     RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='plan_approval_reference_immutable';
 END IF;
 IF OLD.state<>NEW.state AND NOT (
    (OLD.state='Draft' AND NEW.state='Validating') OR
    (OLD.state='Validating' AND NEW.state IN ('Draft','Validated')) OR
    (OLD.state='Validated' AND NEW.state='AwaitingApproval') OR
    (OLD.state='AwaitingApproval' AND NEW.state IN ('Approved','Rejected')) OR
    (OLD.state='Approved' AND NEW.state IN ('Scheduled','Cancelled')) OR
    (OLD.state='Scheduled' AND NEW.state IN ('Running','Paused','Parked','Cancelled','NeedsReconciliation')) OR
    (OLD.state='Running' AND NEW.state IN ('Paused','Parked','Cancelled','NeedsReconciliation')) OR
    (OLD.state IN ('Paused','Parked') AND NEW.state IN ('Scheduled','Parked','Cancelled')) OR
    (OLD.state='NeedsReconciliation' AND NEW.state='Completed')
 ) THEN
    RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='disallowed_plan_state_transition';
 END IF;
 RETURN NEW;
END
$fn$;
