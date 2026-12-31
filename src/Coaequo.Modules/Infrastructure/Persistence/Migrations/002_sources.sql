
CREATE SCHEMA sources;
CREATE TABLE sources.system_connection (
    tenant_id uuid NOT NULL REFERENCES access.tenant(id),
    id uuid NOT NULL,
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
    kind text NOT NULL CHECK (kind IN ('CsvSource','LearnerSimulator')),
    target_namespace text CHECK (target_namespace IN ('primary','secondary','nonidempotent')),
    revision bigint NOT NULL DEFAULT 1 CHECK (revision > 0),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (tenant_id, id),
    CHECK ((kind = 'LearnerSimulator') = (target_namespace IS NOT NULL))
);
CREATE UNIQUE INDEX connection_name ON sources.system_connection(tenant_id, lower(name));

CREATE TABLE sources.dataset (
    tenant_id uuid NOT NULL,
    id uuid NOT NULL,
    connection_id uuid NOT NULL,
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY (tenant_id, id),
    FOREIGN KEY (tenant_id, connection_id) REFERENCES sources.system_connection(tenant_id, id)
);
CREATE UNIQUE INDEX dataset_connection_name ON sources.dataset(tenant_id, connection_id, lower(name));

CREATE TABLE sources.snapshot (
    tenant_id uuid NOT NULL,
    id uuid NOT NULL,
    dataset_id uuid NOT NULL,
    snapshot_version integer NOT NULL CHECK (snapshot_version > 0),
    revision bigint NOT NULL DEFAULT 1 CHECK (revision > 0),
    state text NOT NULL CHECK (state IN ('Receiving','Importing','Profiling','Sealed','Failed','Cancelled')),
    object_key text NOT NULL UNIQUE,
    content_hash text NOT NULL CHECK (content_hash ~ '^[0-9a-f]{64}$'),
    content_length bigint NOT NULL CHECK (content_length > 0),
    encoding text NOT NULL CHECK (encoding IN ('utf-8','windows-1258')),
    delimiter char(1) NOT NULL CHECK (delimiter IN (',',';',chr(9))),
    parser_version integer NOT NULL CHECK (parser_version > 0),
    schema_digest text CHECK (schema_digest ~ '^[0-9a-f]{64}$'),
    read_count bigint NOT NULL DEFAULT 0 CHECK (read_count >= 0),
    accepted_count bigint NOT NULL DEFAULT 0 CHECK (accepted_count >= 0),
    rejected_count bigint NOT NULL DEFAULT 0 CHECK (rejected_count >= 0),
    checkpoint_row bigint NOT NULL DEFAULT 1 CHECK (checkpoint_row >= 1),
    problem_code text,
    requested_by uuid NOT NULL,
    lease_token uuid,
    lease_until timestamptz,
    retries integer NOT NULL DEFAULT 0 CHECK (retries >= 0),
    created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    sealed_at timestamptz,
    PRIMARY KEY (tenant_id, id),
    UNIQUE (tenant_id, dataset_id, snapshot_version),
    FOREIGN KEY (tenant_id, dataset_id) REFERENCES sources.dataset(tenant_id, id),
    CHECK (object_key LIKE replace(tenant_id::text, '-', '') || '/snapshots/%'),
    CHECK (read_count = accepted_count + rejected_count),
    CHECK (checkpoint_row = read_count + 1),
    CHECK ((state = 'Sealed') = (sealed_at IS NOT NULL)),
    CHECK ((lease_token IS NULL) = (lease_until IS NULL))
);
CREATE INDEX snapshot_duplicate ON sources.snapshot(tenant_id, content_hash, created_at DESC);
CREATE INDEX snapshot_work ON sources.snapshot(tenant_id, created_at) WHERE state IN ('Importing','Profiling');

CREATE TABLE sources.schema_field (
    tenant_id uuid NOT NULL,
    snapshot_id uuid NOT NULL,
    ordinal integer NOT NULL CHECK (ordinal BETWEEN 0 AND 127),
    name text NOT NULL CHECK (length(name) BETWEEN 1 AND 128),
    PRIMARY KEY (tenant_id, snapshot_id, ordinal),
    UNIQUE (tenant_id, snapshot_id, name),
    FOREIGN KEY (tenant_id, snapshot_id) REFERENCES sources.snapshot(tenant_id, id)
);
CREATE TABLE sources.source_record (
    tenant_id uuid NOT NULL,
    snapshot_id uuid NOT NULL,
    row_number bigint NOT NULL CHECK (row_number > 1),
    external_id text,
    source_version bigint,
    content_hash text NOT NULL CHECK (content_hash ~ '^[0-9a-f]{64}$'),
    payload jsonb NOT NULL CHECK (jsonb_typeof(payload) = 'object'),
    formats jsonb NOT NULL CHECK (jsonb_typeof(formats) = 'object'),
    PRIMARY KEY (tenant_id, snapshot_id, row_number),
    FOREIGN KEY (tenant_id, snapshot_id) REFERENCES sources.snapshot(tenant_id, id)
);
CREATE TABLE sources.rejected_row (
    tenant_id uuid NOT NULL,
    snapshot_id uuid NOT NULL,
    row_number bigint NOT NULL CHECK (row_number > 1),
    problem_code text NOT NULL,
    PRIMARY KEY (tenant_id, snapshot_id, row_number),
    FOREIGN KEY (tenant_id, snapshot_id) REFERENCES sources.snapshot(tenant_id, id)
);
CREATE TABLE sources.field_profile (
    tenant_id uuid NOT NULL,
    snapshot_id uuid NOT NULL,
    ordinal integer NOT NULL,
    data_type text NOT NULL,
    missing_count bigint NOT NULL CHECK (missing_count >= 0),
    null_count bigint NOT NULL CHECK (null_count >= 0),
    empty_count bigint NOT NULL CHECK (empty_count >= 0),
    placeholder_count bigint NOT NULL CHECK (placeholder_count >= 0),
    value_count bigint NOT NULL CHECK (value_count >= 0),
    distinct_count bigint NOT NULL CHECK (distinct_count >= 0),
    candidate_key boolean NOT NULL,
    classified_personal boolean NOT NULL DEFAULT true,
    PRIMARY KEY (tenant_id, snapshot_id, ordinal),
    FOREIGN KEY (tenant_id, snapshot_id, ordinal) REFERENCES sources.schema_field(tenant_id, snapshot_id, ordinal)
);

CREATE FUNCTION sources.prevent_sealed_change() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $$
BEGIN
    IF OLD.state = 'Sealed' THEN
        RAISE EXCEPTION USING ERRCODE='55000', MESSAGE='sealed_snapshot_immutable';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER sealed_snapshot_immutable BEFORE UPDATE ON sources.snapshot
    FOR EACH ROW EXECUTE FUNCTION sources.prevent_sealed_change();

DO $$
DECLARE table_name text;
BEGIN
    FOREACH table_name IN ARRAY ARRAY['system_connection','dataset','snapshot','schema_field','source_record','rejected_row','field_profile'] LOOP
        EXECUTE format('ALTER TABLE sources.%I ENABLE ROW LEVEL SECURITY', table_name);
        EXECUTE format('ALTER TABLE sources.%I FORCE ROW LEVEL SECURITY', table_name);
        EXECUTE format('CREATE POLICY tenant_scope ON sources.%I USING (tenant_id = access.scoped_tenant()) WITH CHECK (tenant_id = access.scoped_tenant())', table_name);
    END LOOP;
END $$;
-- Child data is append-only and insertions require the expected lifecycle phase.
CREATE POLICY snapshot_importing ON sources.schema_field AS RESTRICTIVE FOR INSERT WITH CHECK (
    EXISTS (SELECT 1 FROM sources.snapshot AS s WHERE s.tenant_id=schema_field.tenant_id AND s.id=schema_field.snapshot_id AND s.state='Importing')
);
CREATE POLICY snapshot_importing ON sources.source_record AS RESTRICTIVE FOR INSERT WITH CHECK (
    EXISTS (SELECT 1 FROM sources.snapshot AS s WHERE s.tenant_id=source_record.tenant_id AND s.id=source_record.snapshot_id AND s.state='Importing')
);
CREATE POLICY snapshot_importing ON sources.rejected_row AS RESTRICTIVE FOR INSERT WITH CHECK (
    EXISTS (SELECT 1 FROM sources.snapshot AS s WHERE s.tenant_id=rejected_row.tenant_id AND s.id=rejected_row.snapshot_id AND s.state='Importing')
);
CREATE POLICY snapshot_profiling ON sources.field_profile AS RESTRICTIVE FOR INSERT WITH CHECK (
    EXISTS (SELECT 1 FROM sources.snapshot AS s WHERE s.tenant_id=field_profile.tenant_id AND s.id=field_profile.snapshot_id AND s.state='Profiling')
);

GRANT USAGE ON SCHEMA sources TO coaequo_app;
GRANT SELECT, INSERT ON ALL TABLES IN SCHEMA sources TO coaequo_app;
GRANT UPDATE (revision,state, schema_digest,read_count,accepted_count,rejected_count,checkpoint_row,problem_code,
    lease_token,lease_until,retries,sealed_at) ON sources.snapshot TO coaequo_app;
