-- Additive S02-T01 schema only. Existing learner pins, hashes and attempts stay as written.
ALTER TABLE sources.system_connection ADD COLUMN source_system text, ADD COLUMN entity_kind text;
ALTER TABLE sources.system_connection ADD CONSTRAINT source_declaration_shape CHECK (
    (source_system IS NULL AND entity_kind IS NULL) OR
    (kind='CsvSource' AND source_system IS NOT NULL AND source_system IN ('LegacyTms','LegacyLms','TargetExport')
        AND entity_kind IS NOT NULL AND entity_kind IN ('learner','course','enrollment')));
ALTER TABLE sources.dataset ADD UNIQUE(tenant_id,id,connection_id);
ALTER TABLE sources.snapshot ADD COLUMN source_connection_id uuid, ADD COLUMN source_system text, ADD COLUMN entity_kind text;
ALTER TABLE sources.snapshot ADD FOREIGN KEY(tenant_id,dataset_id,source_connection_id)
    REFERENCES sources.dataset(tenant_id,id,connection_id);
ALTER TABLE sources.snapshot ADD CONSTRAINT snapshot_declaration_shape CHECK (
    (source_system IS NULL AND entity_kind IS NULL) OR
    (source_connection_id IS NOT NULL AND source_system IS NOT NULL
        AND source_system IN ('LegacyTms','LegacyLms','TargetExport')
        AND entity_kind IS NOT NULL AND entity_kind IN ('learner','course','enrollment')));
-- Legacy rows resolve their original connection through the existing tenant/dataset FK.
-- Do not UPDATE sealed rows to pin a source system we did not originally record.
CREATE FUNCTION sources.pin_snapshot_source() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE origin record;
BEGIN
    SELECT c.id,c.source_system,c.entity_kind INTO origin
      FROM sources.dataset d JOIN sources.system_connection c ON c.tenant_id=d.tenant_id AND c.id=d.connection_id
      WHERE d.tenant_id=NEW.tenant_id AND d.id=NEW.dataset_id AND c.kind='CsvSource';
    IF NOT FOUND OR
       (NEW.source_connection_id IS NOT NULL AND NEW.source_connection_id IS DISTINCT FROM origin.id) OR
       (NEW.source_system IS NOT NULL AND NEW.source_system IS DISTINCT FROM origin.source_system) OR
       (NEW.entity_kind IS NOT NULL AND NEW.entity_kind IS DISTINCT FROM origin.entity_kind) THEN
        RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='snapshot_source_provenance_invalid';
    END IF;
    NEW.source_connection_id:=origin.id;
    NEW.source_system:=origin.source_system;
    NEW.entity_kind:=origin.entity_kind;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER pin_snapshot_source BEFORE INSERT ON sources.snapshot
FOR EACH ROW EXECUTE FUNCTION sources.pin_snapshot_source();

CREATE FUNCTION sources.guard_source_provenance() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF TG_TABLE_NAME='system_connection' THEN
        IF ROW(NEW.tenant_id,NEW.id,NEW.kind,NEW.source_system,NEW.entity_kind)
           IS DISTINCT FROM ROW(OLD.tenant_id,OLD.id,OLD.kind,OLD.source_system,OLD.entity_kind) THEN
            RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='source_connection_provenance_immutable';
        END IF;
    ELSIF ROW(NEW.tenant_id,NEW.id,NEW.dataset_id,NEW.source_connection_id,NEW.source_system,NEW.entity_kind)
       IS DISTINCT FROM ROW(OLD.tenant_id,OLD.id,OLD.dataset_id,OLD.source_connection_id,OLD.source_system,OLD.entity_kind) THEN
        RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='snapshot_source_provenance_immutable';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_connection_provenance BEFORE UPDATE ON sources.system_connection
FOR EACH ROW EXECUTE FUNCTION sources.guard_source_provenance();
CREATE TRIGGER guard_snapshot_provenance BEFORE UPDATE ON sources.snapshot
FOR EACH ROW EXECUTE FUNCTION sources.guard_source_provenance();
CREATE INDEX snapshot_typed_duplicate_idx ON sources.snapshot(tenant_id,source_connection_id,content_hash,encoding,delimiter)
    WHERE source_system IS NOT NULL;

ALTER TABLE sources.source_record ADD COLUMN natural_identity text, ADD COLUMN identity_problem text;
ALTER TABLE sources.source_record ADD CONSTRAINT source_record_identity_projection CHECK (
    (natural_identity IS NULL OR natural_identity ~ '^[A-Z0-9][A-Z0-9._-]{0,127}$')
    AND (identity_problem IS NULL OR identity_problem IN ('source_external_id_invalid','natural_identity_invalid','session_date_ambiguous'))
    AND (natural_identity IS NULL OR identity_problem IS NULL));

ALTER TABLE execution.migration_plan ADD COLUMN plan_shape integer NOT NULL DEFAULT 1;
ALTER TABLE execution.migration_plan
    ALTER COLUMN snapshot_id DROP NOT NULL, ALTER COLUMN mapping_id DROP NOT NULL,
    ALTER COLUMN mapping_version DROP NOT NULL, ALTER COLUMN snapshot_hash DROP NOT NULL,
    ALTER COLUMN mapping_hash DROP NOT NULL;
ALTER TABLE execution.migration_plan ADD CONSTRAINT plan_input_shape CHECK (
    (plan_shape=1 AND snapshot_id IS NOT NULL AND mapping_id IS NOT NULL AND mapping_version IS NOT NULL
        AND snapshot_hash IS NOT NULL AND mapping_hash IS NOT NULL)
    OR (plan_shape=2 AND snapshot_id IS NULL AND mapping_id IS NULL AND mapping_version IS NULL
        AND snapshot_hash IS NULL AND mapping_hash IS NULL));
ALTER TABLE execution.migration_plan ADD CONSTRAINT v2_draft_only_011 CHECK (
    plan_shape=1 OR (state='Draft' AND approval_id IS NULL AND content_hash IS NULL AND started_by IS NULL));
ALTER TABLE execution.migration_plan ADD UNIQUE(tenant_id,id,plan_shape);
CREATE FUNCTION execution.guard_plan_input_shape() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF TG_OP='UPDATE' AND NEW.plan_shape IS DISTINCT FROM OLD.plan_shape THEN
        RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='plan_shape_immutable';
    END IF;
    IF TG_OP='INSERT' AND NEW.plan_shape=2 AND current_user='coaequo_app' THEN
        RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_plan_admission_not_enabled';
    END IF;
    IF TG_OP='INSERT' AND NEW.plan_shape=1 AND EXISTS(
       SELECT 1 FROM sources.snapshot s WHERE s.tenant_id=NEW.tenant_id AND s.id=NEW.snapshot_id
          AND s.source_system IS NOT NULL) THEN
        RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_snapshot_requires_v2';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_plan_input_shape BEFORE INSERT OR UPDATE OF plan_shape ON execution.migration_plan
FOR EACH ROW EXECUTE FUNCTION execution.guard_plan_input_shape();

-- Even a detached review row would leak a V2 draft into the V1 approval surface.
-- Until the V2 approval contract is reviewed at 014, every new approval must belong to V1.
CREATE FUNCTION review.guard_v2_approval_011() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM execution.migration_plan p
       WHERE p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id AND p.plan_shape=1) THEN
        RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_approval_not_enabled';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_v2_approval_011 BEFORE INSERT OR UPDATE OF tenant_id,plan_id ON review.approval
FOR EACH ROW EXECUTE FUNCTION review.guard_v2_approval_011();

-- A V2 plan is the bundle header. Its normalized, immutable inputs are scoped to that exact plan.
CREATE TABLE execution.plan_input_member (
    tenant_id uuid NOT NULL, plan_id uuid NOT NULL, plan_shape integer NOT NULL DEFAULT 2 CHECK(plan_shape=2),
    id uuid NOT NULL, source_connection_id uuid NOT NULL, source_system text NOT NULL,
    entity text NOT NULL CHECK(entity IN ('learner','course','enrollment')), snapshot_id uuid NOT NULL,
    snapshot_hash text NOT NULL CHECK(snapshot_hash ~ '^[0-9a-f]{64}$'),
    snapshot_revision bigint NOT NULL CHECK(snapshot_revision>0),
    schema_version integer NOT NULL CHECK(schema_version>0),
    schema_digest text NOT NULL CHECK(schema_digest ~ '^[0-9a-f]{64}$'),
    projection_revision text NOT NULL CHECK(projection_revision='typed-csv-v1'),
    input_role text NOT NULL, mapping_id uuid, mapping_version bigint, mapping_hash text,
    PRIMARY KEY(tenant_id,plan_id,id),
    UNIQUE(tenant_id,plan_id,snapshot_id),
    UNIQUE(tenant_id,plan_id,id,snapshot_id,entity),
    FOREIGN KEY(tenant_id,plan_id,plan_shape) REFERENCES execution.migration_plan(tenant_id,id,plan_shape),
    FOREIGN KEY(tenant_id,source_connection_id) REFERENCES sources.system_connection(tenant_id,id),
    FOREIGN KEY(tenant_id,snapshot_id) REFERENCES sources.snapshot(tenant_id,id),
    FOREIGN KEY(tenant_id,mapping_id,mapping_version) REFERENCES mapping.mapping_version(tenant_id,mapping_id,version),
    CHECK ((source_system='TargetExport' AND input_role='target_evidence' AND
          mapping_id IS NULL AND mapping_version IS NULL AND mapping_hash IS NULL)
       OR (source_system IN ('LegacyTms','LegacyLms') AND input_role='write_input' AND
          mapping_id IS NOT NULL AND mapping_version IS NOT NULL AND mapping_hash IS NOT NULL
          AND mapping_hash ~ '^[0-9a-f]{64}$'))
);
ALTER TABLE execution.plan_input_member ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.plan_input_member FORCE ROW LEVEL SECURITY;
CREATE POLICY bundle_member_scope ON execution.plan_input_member TO coaequo_app
 USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
-- App can only read staged members until a reviewed V2 command exists.
GRANT SELECT ON execution.plan_input_member TO coaequo_app;
CREATE FUNCTION execution.guard_bundle_member() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF TG_OP<>'INSERT' THEN
        RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_input_immutable';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM sources.snapshot s WHERE s.tenant_id=NEW.tenant_id AND s.id=NEW.snapshot_id
        AND s.state='Sealed' AND s.source_connection_id=NEW.source_connection_id
        AND s.source_system=NEW.source_system AND s.entity_kind=NEW.entity
        AND s.content_hash=NEW.snapshot_hash AND s.revision=NEW.snapshot_revision
        AND s.snapshot_version=NEW.schema_version AND s.schema_digest=NEW.schema_digest)
       OR (NEW.input_role='write_input' AND NOT EXISTS(
         SELECT 1 FROM mapping.mapping_version m
         JOIN mapping.mapping_definition d ON d.tenant_id=m.tenant_id AND d.id=m.mapping_id
         JOIN execution.migration_plan p ON p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id AND p.plan_shape=2
         WHERE m.tenant_id=NEW.tenant_id AND m.mapping_id=NEW.mapping_id AND m.version=NEW.mapping_version
           AND m.content_hash=NEW.mapping_hash AND m.snapshot_id=NEW.snapshot_id
           AND m.snapshot_hash=NEW.snapshot_hash AND m.schema_version=NEW.schema_version
           AND d.state='Published' AND d.revision=m.version AND d.snapshot_id=m.snapshot_id
           AND d.policy_version=m.policy_version AND m.policy_version=p.policy_version)) THEN
        RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_input_provenance_invalid';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_member BEFORE INSERT OR UPDATE OR DELETE ON execution.plan_input_member
FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_member();

ALTER TABLE execution.migration_item ADD COLUMN plan_shape integer NOT NULL DEFAULT 1,
    ADD COLUMN entity text NOT NULL DEFAULT 'learner' CHECK(entity IN ('learner','course','enrollment')),
    ADD COLUMN input_member_id uuid, ADD COLUMN source_snapshot_id uuid;
ALTER TABLE execution.migration_item
    DROP CONSTRAINT migration_item_tenant_id_plan_id_source_row_key,
    ADD CONSTRAINT item_source_input_shape CHECK (
        (plan_shape=1 AND entity='learner' AND input_member_id IS NULL AND source_snapshot_id IS NULL)
        OR (plan_shape=2 AND input_member_id IS NOT NULL AND source_snapshot_id IS NOT NULL)),
    ADD CONSTRAINT v2_item_draft_only_011 CHECK (plan_shape=1 OR (state IN ('Candidate','Held') AND effect_id IS NULL)),
    ADD FOREIGN KEY(tenant_id,plan_id,plan_shape) REFERENCES execution.migration_plan(tenant_id,id,plan_shape),
    ADD FOREIGN KEY(tenant_id,plan_id,input_member_id,source_snapshot_id,entity)
      REFERENCES execution.plan_input_member(tenant_id,plan_id,id,snapshot_id,entity),
    ADD FOREIGN KEY(tenant_id,source_snapshot_id,source_row) REFERENCES sources.source_record(tenant_id,snapshot_id,row_number),
    ADD UNIQUE(tenant_id,id,entity);
CREATE UNIQUE INDEX migration_item_v1_row ON execution.migration_item(tenant_id,plan_id,source_row) WHERE plan_shape=1;
CREATE UNIQUE INDEX migration_item_v2_member_row ON execution.migration_item(tenant_id,plan_id,input_member_id,source_row) WHERE plan_shape=2;
CREATE FUNCTION execution.guard_item_input() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF TG_OP='UPDATE' AND ROW(NEW.plan_shape,NEW.entity,NEW.input_member_id,NEW.source_snapshot_id,NEW.source_row,NEW.source_hash)
       IS DISTINCT FROM ROW(OLD.plan_shape,OLD.entity,OLD.input_member_id,OLD.source_snapshot_id,OLD.source_row,OLD.source_hash) THEN
       RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='item_source_provenance_immutable';
    END IF;
    IF TG_OP='INSERT' AND NEW.plan_shape=2 AND NOT EXISTS (
        SELECT 1 FROM execution.plan_input_member m
        JOIN sources.source_record r ON r.tenant_id=m.tenant_id AND r.snapshot_id=m.snapshot_id
        WHERE m.tenant_id=NEW.tenant_id AND m.plan_id=NEW.plan_id AND m.id=NEW.input_member_id
          AND m.snapshot_id=NEW.source_snapshot_id AND m.entity=NEW.entity AND m.input_role='write_input'
          AND r.row_number=NEW.source_row AND r.content_hash=NEW.source_hash
          AND r.external_id IS NOT DISTINCT FROM NEW.source_external_id) THEN
       RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='item_source_provenance_invalid';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_item_input BEFORE INSERT OR UPDATE ON execution.migration_item
FOR EACH ROW EXECUTE FUNCTION execution.guard_item_input();

ALTER TABLE execution.target_identity_owner DROP CONSTRAINT target_identity_owner_entity_check,
  ADD CONSTRAINT owner_entity_kind CHECK(entity IN ('learner','course','enrollment'));
ALTER TABLE execution.target_effect DROP CONSTRAINT target_effect_entity_check,
  ADD CONSTRAINT effect_entity_kind CHECK(entity IN ('learner','course','enrollment')),
  ADD FOREIGN KEY(tenant_id,item_id,entity) REFERENCES execution.migration_item(tenant_id,id,entity);
ALTER TABLE execution.entity_link DROP CONSTRAINT entity_link_entity_check,
  ADD CONSTRAINT link_entity_kind CHECK(entity IN ('learner','course','enrollment')),
  ADD FOREIGN KEY(tenant_id,item_id,entity) REFERENCES execution.migration_item(tenant_id,id,entity);
ALTER TABLE execution.source_identity_pin ADD COLUMN entity text NOT NULL DEFAULT 'learner'
  CHECK(entity IN ('learner','course','enrollment')),
  DROP CONSTRAINT source_identity_pin_pkey,
  ADD PRIMARY KEY(tenant_id,namespace_id,entity,source_connection_id,source_external_id),
  ADD FOREIGN KEY(tenant_id,first_item_id,entity) REFERENCES execution.migration_item(tenant_id,id,entity);

CREATE FUNCTION execution.guard_v2_effect_011() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF EXISTS (SELECT 1 FROM execution.migration_item i
         WHERE i.tenant_id=NEW.tenant_id AND i.id=NEW.item_id AND i.plan_shape=2) THEN
        RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_dispatch_not_enabled';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_v2_effect_011 BEFORE INSERT OR UPDATE OF item_id ON execution.target_effect
FOR EACH ROW EXECUTE FUNCTION execution.guard_v2_effect_011();
