
CREATE SCHEMA mapping;
CREATE TABLE mapping.mapping_definition (
    tenant_id uuid NOT NULL,
    id uuid NOT NULL,
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
    snapshot_id uuid NOT NULL,
    state text NOT NULL CHECK (state IN ('Draft','Published')),
    revision bigint NOT NULL DEFAULT 1 CHECK (revision > 0),
    policy_version integer NOT NULL CHECK (policy_version > 0),
    created_by uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (tenant_id,id),
    FOREIGN KEY (tenant_id,snapshot_id) REFERENCES sources.snapshot(tenant_id,id)
);
CREATE TABLE mapping.mapping_decision (
    tenant_id uuid NOT NULL,
    mapping_id uuid NOT NULL,
    revision bigint NOT NULL CHECK (revision > 1),
    target_field text NOT NULL CHECK (target_field IN ('employeeNumber','legalName','status','hireDate','sourceVersion')),
    decision text NOT NULL CHECK (decision IN ('Accept','Change','Reject','Defer')),
    reason text NOT NULL CHECK (length(reason) BETWEEN 1 AND 500),
    pipeline jsonb CHECK (jsonb_typeof(pipeline) = 'array'),
    actor_id uuid NOT NULL,
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (tenant_id,mapping_id,revision),
    FOREIGN KEY (tenant_id,mapping_id) REFERENCES mapping.mapping_definition(tenant_id,id),
    CHECK ((decision IN ('Accept','Change')) = (pipeline IS NOT NULL))
);
CREATE INDEX mapping_decision_latest ON mapping.mapping_decision(tenant_id,mapping_id,target_field,revision DESC);
CREATE TABLE mapping.mapping_version (
    tenant_id uuid NOT NULL,
    mapping_id uuid NOT NULL,
    version bigint NOT NULL CHECK (version > 1),
    content_hash text NOT NULL CHECK (content_hash ~ '^[0-9a-f]{64}$'),
    snapshot_id uuid NOT NULL,
    snapshot_hash text NOT NULL CHECK (snapshot_hash ~ '^[0-9a-f]{64}$'),
    schema_version integer NOT NULL CHECK (schema_version > 0),
    policy_version integer NOT NULL CHECK (policy_version > 0),
    fields jsonb NOT NULL CHECK (jsonb_typeof(fields) = 'array'),
    actor_id uuid NOT NULL,
    reason text NOT NULL CHECK (length(reason) BETWEEN 1 AND 500),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (tenant_id,mapping_id,version),
    FOREIGN KEY (tenant_id,mapping_id) REFERENCES mapping.mapping_definition(tenant_id,id),
    FOREIGN KEY (tenant_id,snapshot_id) REFERENCES sources.snapshot(tenant_id,id)
);

CREATE FUNCTION mapping.prevent_published_change() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
    IF OLD.state = 'Published' THEN
        RAISE EXCEPTION USING ERRCODE='55000', MESSAGE='published_mapping_immutable';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER published_mapping_immutable BEFORE UPDATE ON mapping.mapping_definition
    FOR EACH ROW EXECUTE FUNCTION mapping.prevent_published_change();

DO $$
DECLARE table_name text;
BEGIN
    FOREACH table_name IN ARRAY ARRAY['mapping_definition','mapping_decision','mapping_version'] LOOP
        EXECUTE format('ALTER TABLE mapping.%I ENABLE ROW LEVEL SECURITY', table_name);
        EXECUTE format('ALTER TABLE mapping.%I FORCE ROW LEVEL SECURITY', table_name);
        EXECUTE format('CREATE POLICY tenant_scope ON mapping.%I USING (tenant_id = access.scoped_tenant()) WITH CHECK (tenant_id = access.scoped_tenant())', table_name);
    END LOOP;
END $$;
GRANT USAGE ON SCHEMA mapping TO coaequo_app;
GRANT SELECT, INSERT ON ALL TABLES IN SCHEMA mapping TO coaequo_app;
GRANT UPDATE(revision,state) ON mapping.mapping_definition TO coaequo_app;

CREATE POLICY draft_decision_revision ON mapping.mapping_decision AS RESTRICTIVE FOR INSERT WITH CHECK(
    EXISTS(SELECT 1 FROM mapping.mapping_definition d WHERE d.tenant_id=mapping_decision.tenant_id
        AND d.id=mapping_decision.mapping_id AND d.state='Draft' AND d.revision+1=mapping_decision.revision)
);
CREATE POLICY draft_publish_revision ON mapping.mapping_version AS RESTRICTIVE FOR INSERT WITH CHECK(
    EXISTS(SELECT 1 FROM mapping.mapping_definition d WHERE d.tenant_id=mapping_version.tenant_id
        AND d.id=mapping_version.mapping_id AND d.state='Draft' AND d.revision+1=mapping_version.version
        AND d.snapshot_id=mapping_version.snapshot_id AND d.policy_version=mapping_version.policy_version)
);
