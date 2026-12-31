-- Preserve predecessor decisions, exact remaining membership and attempt provenance.
ALTER TABLE review.approval ADD COLUMN supersedes_approval_id uuid,
 ADD COLUMN remaining_pending bigint, ADD COLUMN already_applied bigint;
ALTER TABLE review.approval ADD UNIQUE(tenant_id,plan_id,id);
ALTER TABLE review.approval ADD FOREIGN KEY(tenant_id,plan_id,supersedes_approval_id) REFERENCES review.approval(tenant_id,plan_id,id);
ALTER TABLE execution.migration_plan ADD FOREIGN KEY(tenant_id,id,approval_id) REFERENCES review.approval(tenant_id,plan_id,id);
ALTER TABLE review.approval ADD CHECK (
 (supersedes_approval_id IS NULL AND remaining_pending IS NULL AND already_applied IS NULL) OR
 (supersedes_approval_id IS NOT NULL AND remaining_pending IS NOT NULL AND remaining_pending>0 AND already_applied IS NOT NULL AND already_applied>=0));
DROP INDEX review.approval_one_effective;
CREATE UNIQUE INDEX approval_one_initial ON review.approval(tenant_id,plan_id) WHERE supersedes_approval_id IS NULL;
CREATE UNIQUE INDEX approval_one_successor ON review.approval(tenant_id,supersedes_approval_id) WHERE supersedes_approval_id IS NOT NULL;

CREATE TABLE review.approval_remaining_item(
 tenant_id uuid NOT NULL, approval_id uuid NOT NULL, item_id uuid NOT NULL,
 PRIMARY KEY(tenant_id,approval_id,item_id),
 FOREIGN KEY(tenant_id,approval_id) REFERENCES review.approval(tenant_id,id),
 FOREIGN KEY(tenant_id,item_id) REFERENCES execution.migration_item(tenant_id,id)
);
ALTER TABLE review.approval_remaining_item ENABLE ROW LEVEL SECURITY;
ALTER TABLE review.approval_remaining_item FORCE ROW LEVEL SECURITY;
CREATE POLICY remaining_item_scope ON review.approval_remaining_item TO coaequo_app
 USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
GRANT SELECT,INSERT ON review.approval_remaining_item TO coaequo_app;
CREATE FUNCTION review.guard_remaining_insert() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF current_user='coaequo_app' AND NOT EXISTS(
   SELECT 1 FROM review.approval a JOIN execution.migration_item i ON i.tenant_id=a.tenant_id AND i.plan_id=a.plan_id
    JOIN execution.migration_plan p ON p.tenant_id=a.tenant_id AND p.id=a.plan_id
   WHERE a.tenant_id=NEW.tenant_id AND a.id=NEW.approval_id AND i.id=NEW.item_id AND i.state='Pending'
     AND a.state='Pending' AND a.supersedes_approval_id=p.approval_id AND p.state='Paused'
 ) THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='renewal_membership_immutable'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_remaining_item BEFORE INSERT ON review.approval_remaining_item
 FOR EACH ROW EXECUTE FUNCTION review.guard_remaining_insert();

-- Before this migration the plan approval pointer was immutable. No other approval
-- can legitimately authorize an existing attempt. An ambiguous history fails migration.
ALTER TABLE execution.write_attempt ADD COLUMN approval_id uuid;
UPDATE execution.write_attempt a SET approval_id=p.approval_id
 FROM execution.target_effect e JOIN execution.migration_item i ON i.tenant_id=e.tenant_id AND i.id=e.item_id
 JOIN execution.migration_plan p ON p.tenant_id=i.tenant_id AND p.id=i.plan_id
 JOIN review.approval r ON r.tenant_id=p.tenant_id AND r.id=p.approval_id AND r.plan_id=p.id
 WHERE a.tenant_id=e.tenant_id AND a.effect_id=e.id AND r.state='Approved' AND r.content_hash=p.content_hash
   AND r.decided_at IS NOT NULL AND r.decided_at<=a.happened_at;
ALTER TABLE execution.write_attempt ALTER COLUMN approval_id SET NOT NULL;
ALTER TABLE execution.write_attempt ADD FOREIGN KEY(tenant_id,approval_id) REFERENCES review.approval(tenant_id,id);
ALTER TABLE execution.target_effect ADD COLUMN approval_id uuid;
UPDATE execution.target_effect e SET approval_id=a.approval_id
 FROM execution.write_attempt a WHERE a.tenant_id=e.tenant_id AND a.effect_id=e.id AND a.number=1;
ALTER TABLE execution.target_effect ALTER COLUMN approval_id SET NOT NULL;
ALTER TABLE execution.target_effect ADD FOREIGN KEY(tenant_id,approval_id) REFERENCES review.approval(tenant_id,id);

CREATE OR REPLACE FUNCTION execution.guard_plan_update() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF current_user<>'coaequo_app' THEN RETURN NEW; END IF;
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

CREATE OR REPLACE FUNCTION review.guard_approval_decision() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
   IF current_user<>'coaequo_app' THEN RETURN NEW; END IF;
   IF OLD.state<>'Pending' OR NEW.state NOT IN ('Approved','Rejected') OR NEW.reviewer_id IS NULL OR
      ROW(OLD.tenant_id,OLD.id,OLD.plan_id,OLD.requester_id,OLD.request_reason,OLD.content_hash,OLD.expires_at,OLD.created_at,OLD.supersedes_approval_id,OLD.remaining_pending,OLD.already_applied)
      IS DISTINCT FROM ROW(NEW.tenant_id,NEW.id,NEW.plan_id,NEW.requester_id,NEW.request_reason,NEW.content_hash,NEW.expires_at,NEW.created_at,NEW.supersedes_approval_id,NEW.remaining_pending,NEW.already_applied)
   THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='approval_scope_or_decision_immutable'; END IF;
   RETURN NEW;
END
$fn$;



-- Validated work never re-enters Pending. A renewal cannot turn a historical
-- applied/held/unknown item back into sendable work.
CREATE FUNCTION execution.guard_pending_reentry() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF current_user='coaequo_app' AND NEW.state='Pending' AND OLD.state<>'Pending' AND
    NOT EXISTS(SELECT 1 FROM execution.migration_plan p WHERE p.tenant_id=OLD.tenant_id AND p.id=OLD.plan_id AND p.state='Validating')
 THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='settled_item_cannot_reenter_pending'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_pending_reentry BEFORE UPDATE ON execution.migration_item
 FOR EACH ROW EXECUTE FUNCTION execution.guard_pending_reentry();