-- Forward compatible with disposable stacks that applied the earlier Slice 1 draft schema.
ALTER TABLE access.session ADD COLUMN IF NOT EXISTS authenticated_at timestamptz;
ALTER TABLE execution.migration_plan ADD COLUMN IF NOT EXISTS validation_token uuid;
ALTER TABLE execution.migration_item ADD COLUMN IF NOT EXISTS retry_not_before timestamptz;
ALTER TABLE execution.migration_plan ADD CONSTRAINT migration_job_global_opaque_id UNIQUE(id);

CREATE FUNCTION execution.guard_plan_update() RETURNS trigger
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
       NOT (OLD.state='Validated' AND NEW.state='AwaitingApproval' AND OLD.approval_id IS NULL AND NEW.approval_id IS NOT NULL) THEN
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
CREATE TRIGGER guard_migration_plan BEFORE UPDATE ON execution.migration_plan
FOR EACH ROW EXECUTE FUNCTION execution.guard_plan_update();

CREATE FUNCTION execution.guard_item_write() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE plan_state text;
BEGIN
    -- Synthetic integration fixtures are provisioned by the migrator; runtime roles are not table owners.
    IF current_user<>'coaequo_app' THEN
       IF TG_OP='DELETE' THEN RETURN OLD; END IF;
       RETURN NEW;
    END IF;
    IF TG_OP='INSERT' THEN
       SELECT p.state INTO plan_state FROM execution.migration_plan p WHERE p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id;
       IF plan_state IS DISTINCT FROM 'Validating' THEN
          RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='insert_item_requires_validation';
       END IF;
       RETURN NEW;
    END IF;
    SELECT p.state INTO plan_state FROM execution.migration_plan p WHERE p.tenant_id=OLD.tenant_id AND p.id=OLD.plan_id;
    IF TG_OP='DELETE' THEN
       IF plan_state IS DISTINCT FROM 'Validating' THEN
          RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='validated_item_cannot_be_deleted';
       END IF;
       RETURN OLD;
    END IF;
    IF ROW(NEW.tenant_id,NEW.id,NEW.plan_id,NEW.source_row,NEW.source_hash,NEW.identity,NEW.payload,NEW.payload_digest,
           NEW.operation,NEW.expected_version)
       IS DISTINCT FROM ROW(OLD.tenant_id,OLD.id,OLD.plan_id,OLD.source_row,OLD.source_hash,OLD.identity,OLD.payload,OLD.payload_digest,
           OLD.operation,OLD.expected_version) THEN
        RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='approved_item_wire_contract_immutable';
    END IF;
    IF OLD.effect_id IS NOT NULL AND OLD.effect_id IS DISTINCT FROM NEW.effect_id THEN
        RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='item_effect_reference_immutable';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_migration_item BEFORE INSERT OR UPDATE OR DELETE ON execution.migration_item
FOR EACH ROW EXECUTE FUNCTION execution.guard_item_write();

CREATE FUNCTION review.guard_approval_decision() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
   IF current_user<>'coaequo_app' THEN RETURN NEW; END IF;
   IF OLD.state<>'Pending' OR NEW.state NOT IN ('Approved','Rejected') OR NEW.reviewer_id IS NULL OR
      ROW(OLD.tenant_id,OLD.id,OLD.plan_id,OLD.requester_id,OLD.request_reason,OLD.content_hash,OLD.expires_at,OLD.created_at)
      IS DISTINCT FROM ROW(NEW.tenant_id,NEW.id,NEW.plan_id,NEW.requester_id,NEW.request_reason,NEW.content_hash,NEW.expires_at,NEW.created_at)
   THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='approval_scope_or_decision_immutable'; END IF;
   RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_approval BEFORE UPDATE ON review.approval
FOR EACH ROW EXECUTE FUNCTION review.guard_approval_decision();

REVOKE UPDATE ON execution.target_effect,execution.write_attempt FROM coaequo_app;
GRANT UPDATE(state,evidence) ON execution.target_effect,execution.write_attempt TO coaequo_app;
