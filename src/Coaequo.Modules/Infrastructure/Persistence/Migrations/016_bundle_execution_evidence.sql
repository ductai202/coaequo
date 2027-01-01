-- 016 evidence foundation. No V2 admission or execution rights are introduced.
-- Existing V1 authority, 011 effect guard, 012 link/pin guards, 014 immutable graph
-- and 015 plan/item non-dispatchable checks remain in force. This schema has NO app writer.
-- Future activation requires a separately reviewed forward gate; no persisted definition is rewritten.

ALTER TABLE review.bundle_approval_scope
 ADD CONSTRAINT bundle_wire_scope_key UNIQUE(tenant_id,plan_id,approval_id,approval_shape,namespace_id,scope_digest);
ALTER TABLE review.bundle_approval_item
 ADD CONSTRAINT bundle_wire_selected_item_key UNIQUE(tenant_id,plan_id,approval_id,approval_shape,item_id,entity,selected,logical_digest);
ALTER TABLE execution.plan_dependency
 ADD CONSTRAINT bundle_wire_dependency_key UNIQUE(tenant_id,plan_id,id,child_item_id,parent_kind,parent_identity,parent_item_id,reference_type);

-- The logical intent remains authoritative for plan verification. A resolved wire envelope
-- is separate immutable evidence for a selected, explicitly scoped item; it is not an effect,
-- an ownership claim or authorization to send. No effect key is consumed by this table.
CREATE TABLE execution.bundle_wire_intent (
 tenant_id uuid NOT NULL, id uuid NOT NULL, plan_id uuid NOT NULL,
 item_id uuid NOT NULL, plan_shape int NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 entity text NOT NULL CHECK(entity IN ('learner','course','enrollment')),
 canonical_identity text NOT NULL,
 namespace_id uuid NOT NULL, approval_id uuid NOT NULL,
 selected bool NOT NULL DEFAULT true CHECK(selected),
 scope_digest text NOT NULL CHECK(scope_digest ~ '^[0-9a-f]{64}$'),
 logical_digest text NOT NULL CHECK(logical_digest ~ '^[0-9a-f]{64}$'),
 wire_contract text NOT NULL CHECK(wire_contract='coaequo-bundle-wire-v1'),
 target_contract text NOT NULL CHECK(
     (entity='learner' AND target_contract='sim-learner-v1') OR
     (entity IN ('course','enrollment') AND target_contract='sim-typed-v2')),
 wire_bytes bytea NOT NULL CHECK(octet_length(wire_bytes) BETWEEN 1 AND 262144),
 wire_digest text NOT NULL CHECK(wire_digest=encode(sha256(wire_bytes),'hex')),
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(tenant_id,id),
 UNIQUE(tenant_id,plan_id,item_id),
 UNIQUE(tenant_id,plan_id,id,item_id,entity,namespace_id),
 FOREIGN KEY(tenant_id,plan_id,item_id,plan_shape,entity,canonical_identity)
   REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity,identity),
 FOREIGN KEY(tenant_id,plan_id,item_id,logical_digest)
   REFERENCES execution.bundle_item_intent(tenant_id,plan_id,item_id,logical_digest),
 FOREIGN KEY(tenant_id,plan_id,approval_id,plan_shape,namespace_id,scope_digest)
   REFERENCES review.bundle_approval_scope(tenant_id,plan_id,approval_id,approval_shape,namespace_id,scope_digest),
 FOREIGN KEY(tenant_id,plan_id,approval_id,plan_shape,item_id,entity,selected,logical_digest)
   REFERENCES review.bundle_approval_item(tenant_id,plan_id,approval_id,approval_shape,item_id,entity,selected,logical_digest)
);

-- Only existing approved PlannedItem graph edges are representable now. An approved existing
-- external link needs a future explicit logical reference bound through plan verification,
-- not a replacement for an unresolved edge or an inferred readback.
CREATE TABLE execution.bundle_wire_parent_reference (
 tenant_id uuid NOT NULL, plan_id uuid NOT NULL, intent_id uuid NOT NULL,
 child_item_id uuid NOT NULL, child_entity text NOT NULL DEFAULT 'enrollment' CHECK(child_entity='enrollment'),
 namespace_id uuid NOT NULL, dependency_id uuid NOT NULL,
 parent_kind text NOT NULL CHECK(parent_kind IN ('learner','course')),
 parent_identity text NOT NULL, parent_item_id uuid NOT NULL,
 reference_type text NOT NULL DEFAULT 'PlannedItem' CHECK(reference_type='PlannedItem'),
 parent_target_id bigint NOT NULL CHECK(parent_target_id>0),
 parent_target_version bigint NOT NULL CHECK(parent_target_version>0),
 proof_contract text NOT NULL CHECK(proof_contract='coaequo-parent-read-proof-v1'),
 proof_bytes bytea NOT NULL CHECK(octet_length(proof_bytes) BETWEEN 1 AND 262144),
 proof_digest text NOT NULL CHECK(proof_digest=encode(sha256(proof_bytes),'hex')),
 created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(tenant_id,intent_id,parent_kind),
 CHECK(child_item_id<>parent_item_id),
 FOREIGN KEY(tenant_id,plan_id,intent_id,child_item_id,child_entity,namespace_id)
   REFERENCES execution.bundle_wire_intent(tenant_id,plan_id,id,item_id,entity,namespace_id),
 FOREIGN KEY(tenant_id,plan_id,dependency_id,child_item_id,parent_kind,parent_identity,parent_item_id,reference_type)
   REFERENCES execution.plan_dependency(tenant_id,plan_id,id,child_item_id,parent_kind,parent_identity,parent_item_id,reference_type)
);

CREATE FUNCTION execution.guard_bundle_wire_evidence_016() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_wire_evidence_immutable';
END
$fn$;
CREATE TRIGGER guard_bundle_wire_intent_immutable BEFORE UPDATE OR DELETE ON execution.bundle_wire_intent
FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_wire_evidence_016();
CREATE TRIGGER guard_bundle_wire_parent_immutable BEFORE UPDATE OR DELETE ON execution.bundle_wire_parent_reference
FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_wire_evidence_016();

ALTER TABLE execution.bundle_wire_intent ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.bundle_wire_intent FORCE ROW LEVEL SECURITY;
ALTER TABLE execution.bundle_wire_parent_reference ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.bundle_wire_parent_reference FORCE ROW LEVEL SECURITY;
-- No policy and no scope read/write grant. All runtime roles fail closed until a reviewed
-- forward activation step with exact authorization/current proof, not merely migration success.
REVOKE ALL ON execution.bundle_wire_intent,execution.bundle_wire_parent_reference
 FROM PUBLIC,coaequo_app,coaequo_identity,coaequo_platform,coaequo_discovery,coaequo_cap;
