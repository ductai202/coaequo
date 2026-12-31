ALTER TABLE execution.migration_item ADD COLUMN source_external_id text;
CREATE TABLE execution.entity_link(
   tenant_id uuid NOT NULL REFERENCES access.tenant(id),
   namespace_id uuid NOT NULL,
   entity text NOT NULL DEFAULT 'learner' CHECK(entity='learner'),
   source_connection_id uuid NOT NULL,
   source_external_id text NOT NULL,
   identity text NOT NULL,
   target_id text NOT NULL,
   target_version bigint NOT NULL,
   item_id uuid NOT NULL,
   PRIMARY KEY(tenant_id,namespace_id,entity,source_connection_id,source_external_id),
   UNIQUE(tenant_id,namespace_id,entity,identity),
   FOREIGN KEY(tenant_id,item_id) REFERENCES execution.migration_item(tenant_id,id)
);
ALTER TABLE execution.entity_link ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.entity_link FORCE ROW LEVEL SECURITY;
CREATE POLICY link_scope ON execution.entity_link TO coaequo_app
USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
GRANT SELECT,INSERT,UPDATE(target_id,target_version,item_id) ON execution.entity_link TO coaequo_app;

CREATE FUNCTION execution.guard_external_identity() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
   IF NEW.source_external_id IS DISTINCT FROM OLD.source_external_id THEN
      RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='approved_source_identity_immutable';
   END IF;
   RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_item_external_identity BEFORE UPDATE OF source_external_id ON execution.migration_item
FOR EACH ROW EXECUTE FUNCTION execution.guard_external_identity();
