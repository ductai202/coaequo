-- 016a-1: immutable logical format pin for typed drafts, still validation format v1 only.
-- Nullable historical pins are intentionally preserved: pre-016a CHECK constraints only
-- allowed logical-v1. NULL means that known historical format for shape2; shape1 ignores it.
-- Do not backfill old plan rows (version/identity guards, approved hashes and audit history).
ALTER TABLE execution.migration_plan ADD COLUMN bundle_logical_contract text;
ALTER TABLE execution.migration_plan
 ADD CONSTRAINT bundle_logical_contract_016a CHECK (
  (plan_shape=1 AND bundle_logical_contract IS NULL) OR
  (plan_shape=2 AND (bundle_logical_contract IS NULL OR bundle_logical_contract='coaequo-bundle-logical-v1'))
 );

-- Old and new app versions still validate logical-v1 only. Explicit v2 and unknown
-- values are not admitted even for Draft until a later dual-verifier migration.
CREATE FUNCTION execution.guard_bundle_logical_contract_016a() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.plan_shape=2 AND NEW.bundle_logical_contract IS NULL THEN
   NEW.bundle_logical_contract:='coaequo-bundle-logical-v1';
  END IF;
 ELSIF NEW.bundle_logical_contract IS DISTINCT FROM OLD.bundle_logical_contract OR NEW.plan_shape IS DISTINCT FROM OLD.plan_shape THEN
  RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_logical_contract_immutable';
 END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_logical_contract_016a
 BEFORE INSERT OR UPDATE OF bundle_logical_contract,plan_shape ON execution.migration_plan
 FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_logical_contract_016a();

-- The original plan/item/intent/manifest/approval/effect constraints remain unchanged.
-- No privileges, graph writes, external reads or dispatch activation are introduced.
