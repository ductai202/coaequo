CREATE TABLE reconciliation.reconciliation_run (
  tenant_id uuid NOT NULL,
  id uuid NOT NULL,
  plan_id uuid NOT NULL,
  actor_id uuid NOT NULL,
  state text NOT NULL CHECK(state IN ('Running','Finished','Failed')),
  plan_version bigint NOT NULL,
  total bigint NOT NULL DEFAULT 0,
  matched bigint NOT NULL DEFAULT 0,
  missing bigint NOT NULL DEFAULT 0,
  changed bigint NOT NULL DEFAULT 0,
  duplicates bigint NOT NULL DEFAULT 0,
  unknown bigint NOT NULL DEFAULT 0,
  held bigint NOT NULL DEFAULT 0,
  created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
  completed_at timestamptz,
  PRIMARY KEY (tenant_id,id),
  FOREIGN KEY (tenant_id,plan_id) REFERENCES execution.migration_plan(tenant_id,id)
);
CREATE INDEX reconciliation_recent ON reconciliation.reconciliation_run(tenant_id,plan_id,id DESC);
CREATE UNIQUE INDEX reconciliation_one_inflight ON reconciliation.reconciliation_run(tenant_id,plan_id) WHERE state='Running';
CREATE TABLE reconciliation.mismatch (
  tenant_id uuid NOT NULL,
  run_id uuid NOT NULL,
  source_row bigint NOT NULL,
  item_id uuid NOT NULL,
  target_id text,
  state text NOT NULL,
  reason text NOT NULL,
  PRIMARY KEY (tenant_id,run_id,source_row),
  FOREIGN KEY (tenant_id,run_id) REFERENCES reconciliation.reconciliation_run(tenant_id,id),
  FOREIGN KEY (tenant_id,item_id) REFERENCES execution.migration_item(tenant_id,id)
);
CREATE TABLE execution.child_candidate (
  tenant_id uuid NOT NULL,
  plan_id uuid NOT NULL,
  source_row bigint NOT NULL,
  parent_item_id uuid NOT NULL,
  PRIMARY KEY(tenant_id,plan_id,source_row),
  FOREIGN KEY(tenant_id,plan_id) REFERENCES execution.migration_plan(tenant_id,id),
  FOREIGN KEY(tenant_id,parent_item_id) REFERENCES execution.migration_item(tenant_id,id)
);
DO $policies$
DECLARE item text;
BEGIN
    FOREACH item IN ARRAY ARRAY['reconciliation.reconciliation_run','reconciliation.mismatch','execution.child_candidate']
    LOOP
        EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',item);
        EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',item);
        EXECUTE format('CREATE POLICY tenant_scope ON %s TO coaequo_app USING (tenant_id=access.scoped_tenant()) WITH CHECK (tenant_id=access.scoped_tenant())',item);
        EXECUTE format('GRANT SELECT,INSERT,UPDATE ON %s TO coaequo_app',item);
    END LOOP;
END
$policies$;
