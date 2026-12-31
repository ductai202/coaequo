CREATE INDEX migration_item_sending_lease_idx
 ON execution.migration_item(tenant_id,lease_until,id) WHERE state='Sending';
CREATE INDEX migration_item_unknown_replay_idx
 ON execution.migration_item(tenant_id,retry_not_before,plan_id,source_row)
 WHERE state='Unknown' AND sequence<3;
CREATE INDEX migration_plan_active_oldest_idx
 ON execution.migration_plan(tenant_id,created_at,id) WHERE state IN ('Scheduled','Running');

-- Same source identity cannot move to a different target business identity while an earlier effect is unproven.
CREATE TABLE execution.source_identity_pin(
   tenant_id uuid NOT NULL REFERENCES access.tenant(id),
   namespace_id uuid NOT NULL,
   source_connection_id uuid NOT NULL,
   source_external_id text NOT NULL,
   identity text NOT NULL,
   first_item_id uuid NOT NULL,
   PRIMARY KEY(tenant_id,namespace_id,source_connection_id,source_external_id),
   FOREIGN KEY(tenant_id,first_item_id) REFERENCES execution.migration_item(tenant_id,id)
);
ALTER TABLE execution.source_identity_pin ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.source_identity_pin FORCE ROW LEVEL SECURITY;
CREATE POLICY source_pin_scope ON execution.source_identity_pin TO coaequo_app
USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
GRANT SELECT,INSERT ON execution.source_identity_pin TO coaequo_app;