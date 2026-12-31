-- 014-A: typed mapping publication only. The unshipped migration evolves on new disposable databases.
-- V2 plan admission/approval/effects/dispatch remain blocked by the 011/012 gates.
DO $guard$
BEGIN
 IF EXISTS(SELECT 1 FROM execution.migration_plan WHERE plan_shape=2) OR
    EXISTS(SELECT 1 FROM mapping.mapping_definition d JOIN sources.snapshot s ON s.tenant_id=d.tenant_id AND s.id=d.snapshot_id
       WHERE s.source_system IS NOT NULL) THEN
    RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='unverified_pre014_typed_staging';
 END IF;
END
$guard$;

ALTER TABLE mapping.mapping_definition ALTER COLUMN policy_version DROP NOT NULL,
    ADD COLUMN mapping_shape integer NOT NULL DEFAULT 1,
    ADD COLUMN entity_kind text NOT NULL DEFAULT 'learner',
    ADD COLUMN snapshot_hash text,ADD COLUMN schema_version integer,
    ADD COLUMN source_connection_id uuid,
    ADD COLUMN source_system text,
    ADD COLUMN snapshot_revision bigint,
    ADD COLUMN schema_digest text,
    ADD COLUMN parser_version integer,
    ADD COLUMN projection_revision text,
    ADD COLUMN business_policy_revision_id uuid,
    ADD COLUMN business_policy_revision bigint,
    ADD COLUMN business_policy_digest text;
ALTER TABLE mapping.mapping_definition ADD CONSTRAINT typed_mapping_definition_shape CHECK(
    (mapping_shape=1 AND entity_kind='learner' AND policy_version IS NOT NULL AND snapshot_hash IS NULL AND schema_version IS NULL AND source_connection_id IS NULL AND source_system IS NULL AND snapshot_revision IS NULL AND schema_digest IS NULL AND parser_version IS NULL AND projection_revision IS NULL AND business_policy_revision_id IS NULL AND business_policy_revision IS NULL AND business_policy_digest IS NULL)
 OR (mapping_shape=2 AND entity_kind IN ('learner','course','enrollment') AND policy_version IS NULL
     AND snapshot_hash IS NOT NULL AND snapshot_hash ~ '^[0-9a-f]{64}$' AND schema_version IS NOT NULL AND schema_version>0
     AND source_connection_id IS NOT NULL AND source_system='LegacyTms' AND source_system IS NOT NULL
        AND snapshot_revision IS NOT NULL AND snapshot_revision>0 AND schema_digest IS NOT NULL AND schema_digest ~ '^[0-9a-f]{64}$'
        AND parser_version IS NOT NULL AND parser_version=1 AND projection_revision IS NOT NULL AND projection_revision='typed-csv-v1'
        AND business_policy_revision_id IS NOT NULL AND business_policy_revision IS NOT NULL AND business_policy_revision>0
        AND business_policy_digest IS NOT NULL AND business_policy_digest ~ '^[0-9a-f]{64}$')),
 ADD UNIQUE(tenant_id,id,mapping_shape,entity_kind),
 ADD FOREIGN KEY(tenant_id,source_connection_id) REFERENCES sources.system_connection(tenant_id,id),
 ADD FOREIGN KEY(tenant_id,business_policy_revision,business_policy_revision_id)
      REFERENCES review.business_policy_revision(tenant_id,revision,id);

ALTER TABLE mapping.mapping_version ALTER COLUMN policy_version DROP NOT NULL,
    ADD COLUMN mapping_shape integer NOT NULL DEFAULT 1,
    ADD COLUMN entity_kind text NOT NULL DEFAULT 'learner',
    ADD COLUMN source_connection_id uuid,
    ADD COLUMN source_system text,
    ADD COLUMN snapshot_revision bigint,
    ADD COLUMN schema_digest text,
    ADD COLUMN parser_version integer,
    ADD COLUMN projection_revision text,
    ADD COLUMN business_policy_revision_id uuid,
    ADD COLUMN business_policy_revision bigint,
    ADD COLUMN business_policy_digest text;
ALTER TABLE mapping.mapping_version ADD CONSTRAINT typed_mapping_version_shape CHECK(
    (mapping_shape=1 AND entity_kind='learner' AND policy_version IS NOT NULL AND source_connection_id IS NULL AND source_system IS NULL AND snapshot_revision IS NULL AND schema_digest IS NULL AND parser_version IS NULL AND projection_revision IS NULL AND business_policy_revision_id IS NULL AND business_policy_revision IS NULL AND business_policy_digest IS NULL)
 OR (mapping_shape=2 AND entity_kind IN ('learner','course','enrollment') AND policy_version IS NULL AND source_connection_id IS NOT NULL AND source_system='LegacyTms' AND source_system IS NOT NULL
        AND snapshot_revision IS NOT NULL AND snapshot_revision>0 AND schema_digest IS NOT NULL AND schema_digest ~ '^[0-9a-f]{64}$'
        AND parser_version IS NOT NULL AND parser_version=1 AND projection_revision IS NOT NULL AND projection_revision='typed-csv-v1'
        AND business_policy_revision_id IS NOT NULL AND business_policy_revision IS NOT NULL AND business_policy_revision>0
        AND business_policy_digest IS NOT NULL AND business_policy_digest ~ '^[0-9a-f]{64}$')),
 ADD FOREIGN KEY(tenant_id,mapping_id,mapping_shape,entity_kind)
      REFERENCES mapping.mapping_definition(tenant_id,id,mapping_shape,entity_kind),
 ADD FOREIGN KEY(tenant_id,source_connection_id) REFERENCES sources.system_connection(tenant_id,id),
 ADD FOREIGN KEY(tenant_id,business_policy_revision,business_policy_revision_id)
      REFERENCES review.business_policy_revision(tenant_id,revision,id);

ALTER TABLE mapping.mapping_decision ADD COLUMN mapping_shape integer NOT NULL DEFAULT 1,
    ADD COLUMN entity_kind text NOT NULL DEFAULT 'learner',
    DROP CONSTRAINT mapping_decision_target_field_check,
    ADD CONSTRAINT typed_mapping_decision_field CHECK(
      (mapping_shape=1 AND entity_kind='learner' AND target_field IN ('employeeNumber','legalName','status','hireDate','sourceVersion'))
      OR (mapping_shape=2 AND (
      (entity_kind='learner' AND target_field IN ('employeeNumber','legalName','status'))
      OR (entity_kind='course' AND target_field IN ('courseCode','courseRevision','title'))
      OR (entity_kind='enrollment' AND target_field IN ('sessionStartDate','enrollmentStatus'))))),
    ADD FOREIGN KEY(tenant_id,mapping_id,mapping_shape,entity_kind)
        REFERENCES mapping.mapping_definition(tenant_id,id,mapping_shape,entity_kind);
DROP POLICY draft_publish_revision ON mapping.mapping_version;
CREATE POLICY draft_publish_revision ON mapping.mapping_version AS RESTRICTIVE FOR INSERT WITH CHECK(
    EXISTS(SELECT 1 FROM mapping.mapping_definition d WHERE d.tenant_id=mapping_version.tenant_id
      AND d.id=mapping_version.mapping_id AND d.state='Draft' AND d.revision+1=mapping_version.version
      AND d.snapshot_id=mapping_version.snapshot_id AND d.mapping_shape=mapping_version.mapping_shape
      AND ((d.mapping_shape=1 AND d.policy_version=mapping_version.policy_version) OR
       (d.mapping_shape=2 AND d.business_policy_revision=mapping_version.business_policy_revision
        AND d.business_policy_revision_id=mapping_version.business_policy_revision_id
        AND d.business_policy_digest=mapping_version.business_policy_digest)))
);

-- Exact synthetic rule contract; all fields required, no omissions, writable only LegacyTms.
CREATE FUNCTION mapping.typed_field_specs(kind text)
RETURNS TABLE(ordinal integer,target_field text,source_field text,data_type text,pipeline jsonb,manifest text)
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $fn$
 SELECT x.ord,x.field,x.source,x.dtype,x.steps,x.manifest
 FROM (VALUES
      ('learner',1,'employeeNumber','emp_no','Text','[{"op":"copy","source":"emp_no"},{"op":"trim"},{"op":"normalizeCase","mode":"upper"}]'::jsonb,'employeeNumber|Text|copy(emp_no)|trim|upper'),
      ('learner',2,'legalName','legal_name','Text','[{"op":"copy","source":"legal_name"},{"op":"trim"}]'::jsonb,'legalName|Text|copy(legal_name)|trim'),
      ('learner',3,'status','st_cd','Text','[{"op":"copy","source":"st_cd"},{"op":"trim"},{"op":"mapValue","table":{"1":"Active","2":"Inactive","3":"On leave"}}]'::jsonb,'status|Text|copy(st_cd)|trim|mapValue(1=Active;2=Inactive;3=On leave)'),
      ('course',1,'courseCode','course_code','Text','[{"op":"copy","source":"course_code"},{"op":"trim"},{"op":"normalizeCase","mode":"upper"}]'::jsonb,'courseCode|Text|copy(course_code)|trim|upper'),
      ('course',2,'courseRevision','course_revision','Text','[{"op":"copy","source":"course_revision"},{"op":"trim"},{"op":"normalizeCase","mode":"upper"}]'::jsonb,'courseRevision|Text|copy(course_revision)|trim|upper'),
      ('course',3,'title','title','Text','[{"op":"copy","source":"title"},{"op":"trim"}]'::jsonb,'title|Text|copy(title)|trim'),
      ('enrollment',1,'sessionStartDate','session_start_date','Date','[{"op":"copy","source":"session_start_date"},{"op":"parseDate","format":"yyyy-MM-dd"}]'::jsonb,'sessionStartDate|Date|copy(session_start_date)|parseDate(yyyy-MM-dd)'),
      ('enrollment',2,'enrollmentStatus','enrollment_status','Text','[{"op":"copy","source":"enrollment_status"},{"op":"trim"},{"op":"mapValue","table":{"Enrolled":"Enrolled","InProgress":"InProgress","Completed":"Completed"}}]'::jsonb,'enrollmentStatus|Text|copy(enrollment_status)|trim|mapValue(Completed=Completed;Enrolled=Enrolled;InProgress=InProgress)')
 ) AS x(entity,ord,field,source,dtype,steps,manifest)
 WHERE x.entity=kind
$fn$;
CREATE FUNCTION mapping.typed_pipeline_normalized(pipeline jsonb) RETURNS jsonb
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $fn$
 SELECT CASE WHEN jsonb_typeof(pipeline)='array' THEN
    (SELECT jsonb_agg(jsonb_strip_nulls(x.step) ORDER BY x.ord)
       FROM jsonb_array_elements(pipeline) WITH ORDINALITY x(step,ord)) END
$fn$;
CREATE FUNCTION mapping.typed_mapping_digest(tenant uuid,map_id uuid,map_version bigint,snapshot uuid,snapshot_sha text,
    snapshot_rev bigint,schema_rev integer,schema_sha text,parser_rev integer,projection text,connection uuid,
    source text,kind text,policy_id uuid,policy_rev bigint,policy_sha text) RETURNS text
LANGUAGE sql IMMUTABLE SET search_path=pg_catalog AS $fn$
 SELECT encode(sha256(convert_to(concat_ws(chr(10),'coaequo-typed-mapping-v2',tenant::text,map_id::text,map_version::text,
   snapshot::text,snapshot_sha,snapshot_rev::text,schema_rev::text,schema_sha,parser_rev::text,projection,connection::text,
   source,kind,policy_id::text,policy_rev::text,policy_sha,'sealed-positive-source-version-v1',
   (SELECT string_agg(f.manifest,chr(10) ORDER BY f.ordinal) FROM mapping.typed_field_specs(kind) f))||chr(10),'UTF8')),'hex')
$fn$;
CREATE FUNCTION mapping.typed_pins_current(tenant uuid,snapshot uuid,snapshot_sha text,snapshot_rev bigint,
    schema_rev integer,schema_sha text,parser_rev integer,projection text,connection uuid,source text,kind text,
    policy_id uuid,policy_rev bigint,policy_sha text) RETURNS boolean
LANGUAGE sql STABLE SET search_path=pg_catalog AS $fn$
 SELECT source='LegacyTms' AND projection='typed-csv-v1' AND EXISTS(
   SELECT 1 FROM sources.snapshot s WHERE s.tenant_id=tenant AND s.id=snapshot AND s.state='Sealed'
   AND s.accepted_count>0 AND s.source_connection_id=connection AND s.source_system=source AND s.entity_kind=kind
   AND s.content_hash=snapshot_sha AND s.revision=snapshot_rev AND s.snapshot_version=schema_rev
   AND s.schema_digest=schema_sha AND s.parser_version=parser_rev
   AND NOT EXISTS(SELECT 1 FROM sources.snapshot n WHERE n.tenant_id=s.tenant_id AND n.dataset_id=s.dataset_id
     AND n.snapshot_version>s.snapshot_version AND n.state='Sealed'))
 AND EXISTS(SELECT 1 FROM review.business_policy_current c JOIN review.business_policy_revision r
   ON r.tenant_id=c.tenant_id AND r.revision=c.revision AND r.id=c.revision_id
   WHERE c.tenant_id=tenant AND r.id=policy_id AND r.revision=policy_rev AND r.content_hash=policy_sha
   AND r.policy_contract='synthetic-br-v1')
$fn$;
CREATE FUNCTION mapping.lock_typed_mapping_actor(tenant uuid,actor uuid) RETURNS void
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF current_user='coaequo_app' AND NOT review.lock_conflict_actor(tenant,actor,'Engineer') THEN
   RAISE EXCEPTION USING ERRCODE='42501',MESSAGE='engineer_role_revoked';
 END IF;
 -- The service takes this before the mapping row; raw table writers cannot wait in reverse order.
 IF NOT pg_try_advisory_xact_lock(hashtextextended('source-import:'||tenant::text,0)) THEN
   RAISE EXCEPTION USING ERRCODE='55P03',MESSAGE='source_admission_busy';
 END IF;
END
$fn$;

CREATE FUNCTION mapping.guard_typed_mapping_definition() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE actor uuid;
BEGIN
 IF TG_OP='UPDATE' AND NEW.mapping_shape IS DISTINCT FROM OLD.mapping_shape THEN
   RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='mapping_shape_immutable';
 END IF;
 IF NEW.mapping_shape=1 THEN
   IF TG_OP='INSERT' AND EXISTS(SELECT 1 FROM sources.snapshot s WHERE s.tenant_id=NEW.tenant_id AND s.id=NEW.snapshot_id AND s.source_system IS NOT NULL) THEN
     RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_snapshot_requires_v2';
   END IF;
   RETURN NEW;
 END IF;
 IF TG_OP='INSERT' THEN
   actor:=NEW.created_by;
   IF NEW.state<>'Draft' OR NEW.revision<>1 THEN
      RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_mapping_requires_draft';
   END IF;
 ELSE
   IF OLD.state<>'Draft' OR NEW.revision<>OLD.revision+1 OR
      (to_jsonb(NEW)-ARRAY['state','revision']) IS DISTINCT FROM (to_jsonb(OLD)-ARRAY['state','revision']) THEN
      RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='typed_mapping_pins_immutable';
   END IF;
   IF NEW.state='Draft' THEN
      SELECT d.actor_id INTO actor FROM mapping.mapping_decision d WHERE d.tenant_id=NEW.tenant_id
       AND d.mapping_id=NEW.id AND d.revision=NEW.revision AND d.mapping_shape=2;
   ELSIF NEW.state='Published' THEN
      SELECT v.actor_id INTO actor FROM mapping.mapping_version v WHERE v.tenant_id=NEW.tenant_id
       AND v.mapping_id=NEW.id AND v.version=NEW.revision AND v.mapping_shape=2;
   END IF;
   IF actor IS NULL THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_mapping_revision_evidence_required'; END IF;
 END IF;
 PERFORM mapping.lock_typed_mapping_actor(NEW.tenant_id,actor);
 IF NOT coalesce(mapping.typed_pins_current(NEW.tenant_id,NEW.snapshot_id,NEW.snapshot_hash,NEW.snapshot_revision,NEW.schema_version,NEW.schema_digest,NEW.parser_version,NEW.projection_revision,NEW.source_connection_id,NEW.source_system,NEW.entity_kind,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest),false) THEN
    RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_mapping_pin_invalid';
 END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_typed_mapping_definition BEFORE INSERT OR UPDATE ON mapping.mapping_definition
 FOR EACH ROW EXECUTE FUNCTION mapping.guard_typed_mapping_definition();

CREATE FUNCTION mapping.guard_typed_mapping_decision() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE d mapping.mapping_definition%ROWTYPE; spec record;
BEGIN
 IF TG_OP<>'INSERT' THEN
   IF OLD.mapping_shape=2 THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='typed_mapping_decision_immutable'; END IF;
   IF TG_OP='DELETE' THEN RETURN OLD; ELSE RETURN NEW; END IF;
 END IF;
 IF NEW.mapping_shape=1 THEN RETURN NEW; END IF;
 PERFORM mapping.lock_typed_mapping_actor(NEW.tenant_id,NEW.actor_id);
 SELECT * INTO d FROM mapping.mapping_definition x WHERE x.tenant_id=NEW.tenant_id AND x.id=NEW.mapping_id;
 SELECT * INTO spec FROM mapping.typed_field_specs(NEW.entity_kind) f WHERE f.target_field=NEW.target_field;
 IF d.mapping_shape IS DISTINCT FROM 2 OR d.entity_kind IS DISTINCT FROM NEW.entity_kind OR d.state IS DISTINCT FROM 'Draft'
    OR NEW.revision<>d.revision+1 OR spec.target_field IS NULL
    OR NOT coalesce(mapping.typed_pins_current(d.tenant_id,d.snapshot_id,d.snapshot_hash,d.snapshot_revision,d.schema_version,d.schema_digest,d.parser_version,d.projection_revision,d.source_connection_id,d.source_system,d.entity_kind,d.business_policy_revision_id,d.business_policy_revision,d.business_policy_digest),false)
    OR (NEW.pipeline IS NOT NULL AND (mapping.typed_pipeline_normalized(NEW.pipeline) IS DISTINCT FROM spec.pipeline OR
     NOT EXISTS(SELECT 1 FROM sources.schema_field s WHERE s.tenant_id=d.tenant_id AND s.snapshot_id=d.snapshot_id AND s.name=spec.source_field))) THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_mapping_decision_invalid';
 END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_typed_mapping_decision BEFORE INSERT OR UPDATE OR DELETE ON mapping.mapping_decision
 FOR EACH ROW EXECUTE FUNCTION mapping.guard_typed_mapping_decision();

CREATE FUNCTION mapping.guard_typed_mapping_version() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE d mapping.mapping_definition%ROWTYPE; spec record; field jsonb; chosen jsonb;
BEGIN
 IF TG_OP<>'INSERT' THEN
   IF OLD.mapping_shape=2 THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='typed_mapping_version_immutable'; END IF;
   IF TG_OP='DELETE' THEN RETURN OLD; ELSE RETURN NEW; END IF;
 END IF;
 IF NEW.mapping_shape=1 THEN RETURN NEW; END IF;
 PERFORM mapping.lock_typed_mapping_actor(NEW.tenant_id,NEW.actor_id);
 SELECT * INTO d FROM mapping.mapping_definition x WHERE x.tenant_id=NEW.tenant_id AND x.id=NEW.mapping_id;
 IF d.mapping_shape IS DISTINCT FROM 2 OR d.state IS DISTINCT FROM 'Draft' OR NEW.version<>d.revision+1
    OR ROW(NEW.snapshot_id,NEW.snapshot_hash,NEW.snapshot_revision,NEW.schema_version,NEW.schema_digest,NEW.parser_version,NEW.projection_revision,NEW.source_connection_id,NEW.source_system,NEW.entity_kind,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest) IS DISTINCT FROM ROW(d.snapshot_id,d.snapshot_hash,d.snapshot_revision,d.schema_version,d.schema_digest,d.parser_version,d.projection_revision,d.source_connection_id,d.source_system,d.entity_kind,d.business_policy_revision_id,d.business_policy_revision,d.business_policy_digest)
    OR NOT coalesce(mapping.typed_pins_current(NEW.tenant_id,NEW.snapshot_id,NEW.snapshot_hash,NEW.snapshot_revision,NEW.schema_version,NEW.schema_digest,NEW.parser_version,NEW.projection_revision,NEW.source_connection_id,NEW.source_system,NEW.entity_kind,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest),false)
    OR NEW.content_hash IS DISTINCT FROM mapping.typed_mapping_digest(NEW.tenant_id,NEW.mapping_id,NEW.version,NEW.snapshot_id,NEW.snapshot_hash,NEW.snapshot_revision,NEW.schema_version,NEW.schema_digest,NEW.parser_version,NEW.projection_revision,NEW.source_connection_id,NEW.source_system,NEW.entity_kind,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest)
    OR jsonb_array_length(NEW.fields)<>(SELECT count(*) FROM mapping.typed_field_specs(NEW.entity_kind)) THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_mapping_version_invalid';
 END IF;
 FOR spec IN SELECT * FROM mapping.typed_field_specs(NEW.entity_kind) LOOP
    field:=NEW.fields -> (spec.ordinal-1);
    SELECT x.pipeline INTO chosen FROM mapping.mapping_decision x WHERE x.tenant_id=d.tenant_id AND x.mapping_id=d.id
      AND x.target_field=spec.target_field AND x.revision<=d.revision ORDER BY x.revision DESC LIMIT 1;
    IF jsonb_typeof(field) IS DISTINCT FROM 'object' OR (field-ARRAY['targetField','dataType','required','pipeline'])<>'{}'::jsonb
       OR field->>'targetField' IS DISTINCT FROM spec.target_field OR field->>'dataType' IS DISTINCT FROM spec.data_type
       OR field->'required' IS DISTINCT FROM 'true'::jsonb
       OR mapping.typed_pipeline_normalized(field->'pipeline') IS DISTINCT FROM spec.pipeline
       OR mapping.typed_pipeline_normalized(chosen) IS DISTINCT FROM spec.pipeline THEN
       RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_mapping_required_decision_invalid';
    END IF;
 END LOOP;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_typed_mapping_version BEFORE INSERT OR UPDATE OR DELETE ON mapping.mapping_version
 FOR EACH ROW EXECUTE FUNCTION mapping.guard_typed_mapping_version();

-- 014-A pins exact typed policy and input roles without permitting a V2 plan write/admission.
ALTER TABLE execution.migration_plan ALTER COLUMN policy_version DROP NOT NULL,
 ADD COLUMN business_policy_revision_id uuid,ADD COLUMN business_policy_revision bigint,ADD COLUMN business_policy_digest text,
 ADD CONSTRAINT plan_business_policy_shape CHECK((plan_shape=1 AND policy_version IS NOT NULL
   AND business_policy_revision_id IS NULL AND business_policy_revision IS NULL AND business_policy_digest IS NULL)
   OR (plan_shape=2 AND policy_version IS NULL AND business_policy_revision_id IS NOT NULL
    AND business_policy_revision IS NOT NULL AND business_policy_revision>0
    AND business_policy_digest IS NOT NULL AND business_policy_digest ~ '^[0-9a-f]{64}$')),
 ADD FOREIGN KEY(tenant_id,business_policy_revision,business_policy_revision_id)
    REFERENCES review.business_policy_revision(tenant_id,revision,id);

ALTER TABLE execution.plan_input_member ADD COLUMN parser_version integer NOT NULL CHECK(parser_version>0),
 DROP CONSTRAINT plan_input_member_check,
 ADD CONSTRAINT member_role_014 CHECK(
 ((source_system='TargetExport' AND input_role='target_evidence') OR (source_system='LegacyLms' AND input_role='source_evidence'))
   AND mapping_id IS NULL AND mapping_version IS NULL AND mapping_hash IS NULL
 OR (source_system='LegacyTms' AND input_role='write_input' AND mapping_id IS NOT NULL
     AND mapping_version IS NOT NULL AND mapping_hash IS NOT NULL AND mapping_hash ~ '^[0-9a-f]{64}$'));

CREATE OR REPLACE FUNCTION execution.guard_bundle_member() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_input_immutable'; END IF;
 IF NOT EXISTS(SELECT 1 FROM sources.snapshot s WHERE s.tenant_id=NEW.tenant_id AND s.id=NEW.snapshot_id
    AND s.state='Sealed' AND s.source_connection_id=NEW.source_connection_id AND s.source_system=NEW.source_system
    AND s.entity_kind=NEW.entity AND s.content_hash=NEW.snapshot_hash AND s.revision=NEW.snapshot_revision
    AND s.snapshot_version=NEW.schema_version AND s.schema_digest=NEW.schema_digest AND s.parser_version=NEW.parser_version)
 OR NOT EXISTS(SELECT 1 FROM execution.migration_plan p JOIN review.business_policy_current c ON c.tenant_id=p.tenant_id
    JOIN review.business_policy_revision r ON r.tenant_id=c.tenant_id AND r.revision=c.revision AND r.id=c.revision_id
    WHERE p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id AND p.plan_shape=2
     AND r.id=p.business_policy_revision_id AND r.revision=p.business_policy_revision AND r.content_hash=p.business_policy_digest)
 OR (NEW.input_role='write_input' AND NOT EXISTS(
    SELECT 1 FROM mapping.mapping_version m JOIN mapping.mapping_definition d ON d.tenant_id=m.tenant_id AND d.id=m.mapping_id
    JOIN execution.migration_plan p ON p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id AND p.plan_shape=2
    WHERE m.tenant_id=NEW.tenant_id AND m.mapping_id=NEW.mapping_id AND m.version=NEW.mapping_version
     AND m.content_hash=NEW.mapping_hash AND m.mapping_shape=2 AND d.mapping_shape=2 AND d.state='Published' AND d.revision=m.version
     AND m.entity_kind=NEW.entity AND m.source_system=NEW.source_system AND m.source_connection_id=NEW.source_connection_id
     AND m.snapshot_id=NEW.snapshot_id AND m.snapshot_hash=NEW.snapshot_hash AND m.snapshot_revision=NEW.snapshot_revision
     AND m.schema_version=NEW.schema_version AND m.schema_digest=NEW.schema_digest AND m.parser_version=NEW.parser_version AND m.projection_revision=NEW.projection_revision
     AND m.business_policy_revision_id=p.business_policy_revision_id AND m.business_policy_revision=p.business_policy_revision
     AND m.business_policy_digest=p.business_policy_digest)) THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_input_provenance_invalid';
 END IF;
 RETURN NEW;
END
$fn$;

-- 014-B validation-only. This draft migration must not be reused on an already migrated database.
ALTER TABLE execution.migration_plan DROP CONSTRAINT v2_draft_only_011,
 ADD COLUMN bundle_member_count int,ADD COLUMN bundle_manifest_hash text,ADD COLUMN typed_contract text,
 ADD COLUMN typed_atomic bool,ADD COLUMN typed_parent_atomic bool,ADD COLUMN typed_keyed bool,
 ADD COLUMN typed_retention_seconds int,ADD COLUMN typed_writable_kinds text[],
 ADD COLUMN validation_actor_id uuid,ADD COLUMN blocked bigint NOT NULL DEFAULT 0,
 ADD CONSTRAINT bundle_validation_shape CHECK(
  (plan_shape=1 AND bundle_member_count IS NULL AND bundle_manifest_hash IS NULL AND typed_contract IS NULL
   AND typed_atomic IS NULL AND typed_parent_atomic IS NULL AND typed_keyed IS NULL AND typed_retention_seconds IS NULL
   AND typed_writable_kinds IS NULL AND validation_actor_id IS NULL AND blocked=0)
  OR (plan_shape=2 AND bundle_member_count IS NOT NULL AND bundle_member_count BETWEEN 1 AND 12 AND bundle_manifest_hash IS NOT NULL AND bundle_manifest_hash ~ '^[0-9a-f]{64}$'
   AND typed_contract='sim-typed-v2' AND target_contract='sim-learner-v1'
   AND typed_atomic IS NOT NULL AND typed_parent_atomic IS NOT NULL AND typed_keyed IS NOT NULL
   AND typed_retention_seconds IS NOT NULL AND typed_retention_seconds>=0 AND typed_writable_kinds IS NOT NULL
   AND parent_plan_id IS NULL AND approval_id IS NULL AND started_by IS NULL
   AND state IN ('Draft','Validating','Validated')
   AND ((state='Validating')=(validation_token IS NOT NULL)) AND ((state='Validating')=(validation_actor_id IS NOT NULL))
   AND (state='Validated')=(content_hash IS NOT NULL) AND (content_hash IS NULL OR content_hash ~ '^[0-9a-f]{64}$')
   AND total=eligible+held+blocked+unchanged+duplicate AND least(total,eligible,held,blocked,unchanged,duplicate,rejected)>=0
   AND (state='Validated' OR (total=0 AND rejected=0))));
ALTER TABLE execution.plan_input_member ADD COLUMN dataset_id uuid NOT NULL,
 ADD COLUMN accepted_rows bigint NOT NULL CHECK(accepted_rows>=0),
 ADD COLUMN rejected_rows bigint NOT NULL CHECK(rejected_rows>=0),
 ADD COLUMN content_bytes bigint NOT NULL CHECK(content_bytes>0),
 ADD UNIQUE(tenant_id,plan_id,dataset_id),
 ADD FOREIGN KEY(tenant_id,dataset_id,source_connection_id) REFERENCES sources.dataset(tenant_id,id,connection_id);
GRANT INSERT ON execution.plan_input_member TO coaequo_app;

ALTER TABLE execution.migration_item DROP CONSTRAINT migration_item_state_check,
 DROP CONSTRAINT migration_item_check,DROP CONSTRAINT v2_item_draft_only_011,
 ADD COLUMN duplicate_of_item_id uuid,
 ADD CONSTRAINT item_state_by_shape CHECK(
 (plan_shape=1 AND state IN ('Candidate','Pending','Held','Duplicate','Unchanged','Sending','Applied','Unknown','Rejected')
  AND duplicate_of_item_id IS NULL
  AND (state NOT IN ('Pending','Sending','Applied','Unknown') OR
       (identity IS NOT NULL AND payload IS NOT NULL AND length(payload_digest)=64 AND operation IN ('create','update'))))
 OR (plan_shape=2 AND state IN ('Candidate','Pending','Held','Blocked','Duplicate','Unchanged')
  AND payload IS NULL AND payload_digest IS NULL AND effect_id IS NULL AND sequence=0 AND lease_epoch=0
  AND lease_until IS NULL AND retry_not_before IS NULL AND target_id IS NULL AND target_version IS NULL
  AND (state<>'Pending' OR (identity IS NOT NULL AND operation IN ('create','update')))
  AND ((state='Duplicate')=(duplicate_of_item_id IS NOT NULL)))),
 ADD UNIQUE(tenant_id,plan_id,id,plan_shape,entity),
 ADD UNIQUE(tenant_id,plan_id,id,plan_shape,entity,identity),
 ADD FOREIGN KEY(tenant_id,plan_id,duplicate_of_item_id,plan_shape,entity)
 REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity);

CREATE TABLE execution.bundle_item_intent (
 tenant_id uuid NOT NULL,plan_id uuid NOT NULL,item_id uuid NOT NULL,plan_shape integer NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 entity text NOT NULL,contract text NOT NULL CHECK(contract='coaequo-logical-intent-v1'),
 logical_bytes bytea NOT NULL CHECK(octet_length(logical_bytes) BETWEEN 1 AND 262144),
 logical_digest text NOT NULL CHECK(logical_digest=encode(sha256(logical_bytes),'hex')),
 PRIMARY KEY(tenant_id,plan_id,item_id),
 FOREIGN KEY(tenant_id,plan_id,item_id,plan_shape,entity) REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity)
);
CREATE TABLE execution.plan_dependency (
 tenant_id uuid NOT NULL,plan_id uuid NOT NULL,id uuid NOT NULL,plan_shape integer NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 child_item_id uuid NOT NULL,child_entity text NOT NULL DEFAULT 'enrollment' CHECK(child_entity='enrollment'),
 parent_kind text NOT NULL CHECK(parent_kind IN ('learner','course')),parent_identity text NOT NULL,
 parent_item_id uuid,reference_type text NOT NULL CHECK(reference_type IN ('PlannedItem','Unresolved')),
 state text NOT NULL CHECK(state IN ('WaitingForParent','Blocked')),reason_code text,
 PRIMARY KEY(tenant_id,plan_id,id),UNIQUE(tenant_id,plan_id,child_item_id,parent_kind),
 CHECK((reference_type='PlannedItem')=(parent_item_id IS NOT NULL)),
 CHECK((state='WaitingForParent')=(reason_code IS NULL)),
 FOREIGN KEY(tenant_id,plan_id,child_item_id,plan_shape,child_entity) REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity),
 FOREIGN KEY(tenant_id,plan_id,parent_item_id,plan_shape,parent_kind,parent_identity)
 REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity,identity)
);
ALTER TABLE review.conflict_resolution ADD UNIQUE(tenant_id,case_id,generation_id,id);
CREATE TABLE execution.bundle_item_resolution (
 tenant_id uuid NOT NULL,plan_id uuid NOT NULL,item_id uuid NOT NULL,plan_shape integer NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 entity text NOT NULL,case_id uuid NOT NULL,generation_id uuid NOT NULL,receipt_id uuid NOT NULL,case_version bigint NOT NULL,
 policy_revision_id uuid NOT NULL,policy_revision bigint NOT NULL,policy_digest text NOT NULL,evidence_digest text NOT NULL,
 PRIMARY KEY(tenant_id,plan_id,item_id,case_id),
 FOREIGN KEY(tenant_id,plan_id,item_id,plan_shape,entity) REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity),
 FOREIGN KEY(tenant_id,case_id,generation_id,receipt_id) REFERENCES review.conflict_resolution(tenant_id,case_id,generation_id,id)
);

CREATE TABLE execution.bundle_item_evidence (
 tenant_id uuid NOT NULL,plan_id uuid NOT NULL,item_id uuid NOT NULL,plan_shape integer NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 item_entity text NOT NULL,member_id uuid NOT NULL,snapshot_id uuid NOT NULL,entity text NOT NULL,row_number bigint NOT NULL,
 record_hash text NOT NULL CHECK(record_hash ~ '^[0-9a-f]{64}$'),purpose text NOT NULL,
 PRIMARY KEY(tenant_id,plan_id,item_id,member_id,row_number,purpose),
 FOREIGN KEY(tenant_id,plan_id,item_id,plan_shape,item_entity) REFERENCES execution.migration_item(tenant_id,plan_id,id,plan_shape,entity),
 FOREIGN KEY(tenant_id,plan_id,member_id,snapshot_id,entity) REFERENCES execution.plan_input_member(tenant_id,plan_id,id,snapshot_id,entity),
 FOREIGN KEY(tenant_id,snapshot_id,row_number) REFERENCES sources.source_record(tenant_id,snapshot_id,row_number)
);
DO $fn$
DECLARE tab text;
BEGIN
 FOREACH tab IN ARRAY ARRAY['bundle_item_intent','plan_dependency','bundle_item_resolution','bundle_item_evidence'] LOOP
  EXECUTE format('ALTER TABLE execution.%I ENABLE ROW LEVEL SECURITY',tab);
  EXECUTE format('ALTER TABLE execution.%I FORCE ROW LEVEL SECURITY',tab);
  EXECUTE format('CREATE POLICY bundle_scope ON execution.%I TO coaequo_app USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant())',tab);
  EXECUTE format('GRANT SELECT,INSERT ON execution.%I TO coaequo_app',tab);
 END LOOP;
END
$fn$;

-- Row UPDATE runs before the trigger and may hold the tuple; never wait on the source advisory in this position.
CREATE FUNCTION sources.guard_typed_seal_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF current_user<>'coaequo_app' OR NEW.source_system IS NULL OR NEW.state<>'Sealed' THEN RETURN NEW; END IF;
 IF TG_OP='INSERT' THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_sealed_insert_not_allowed'; END IF;
 IF NOT pg_try_advisory_xact_lock(hashtextextended('source-import:'||NEW.tenant_id::text,0))
 THEN RAISE EXCEPTION USING ERRCODE='55P03',MESSAGE='source_admission_busy'; END IF;
 IF OLD.state<>'Profiling' OR OLD.lease_token IS NULL OR OLD.lease_until<=clock_timestamp()
  OR NEW.lease_token IS NOT NULL OR NEW.lease_until IS NOT NULL OR NEW.sealed_at IS NULL OR NEW.revision<>OLD.revision+1
  OR NEW.schema_digest IS NULL OR NEW.schema_digest IS DISTINCT FROM OLD.schema_digest
  OR ROW(NEW.read_count,NEW.accepted_count,NEW.rejected_count,NEW.checkpoint_row) IS DISTINCT FROM
     ROW(OLD.read_count,OLD.accepted_count,OLD.rejected_count,OLD.checkpoint_row)
  OR NEW.accepted_count<>(SELECT count(*) FROM sources.source_record r WHERE r.tenant_id=NEW.tenant_id AND r.snapshot_id=NEW.id)
  OR NEW.rejected_count<>(SELECT count(*) FROM sources.rejected_row r WHERE r.tenant_id=NEW.tenant_id AND r.snapshot_id=NEW.id)
  OR (SELECT count(*) FROM sources.schema_field f WHERE f.tenant_id=NEW.tenant_id AND f.snapshot_id=NEW.id)<2
  OR EXISTS(SELECT 1 FROM sources.schema_field f WHERE f.tenant_id=NEW.tenant_id AND f.snapshot_id=NEW.id
    AND NOT EXISTS(SELECT 1 FROM sources.field_profile p WHERE p.tenant_id=f.tenant_id AND p.snapshot_id=f.snapshot_id
       AND p.ordinal=f.ordinal AND p.missing_count+p.null_count+p.empty_count+p.placeholder_count+p.value_count=NEW.accepted_count))
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_source_seal_invalid'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER zz_guard_typed_seal_014 BEFORE INSERT OR UPDATE OF state ON sources.snapshot
 FOR EACH ROW EXECUTE FUNCTION sources.guard_typed_seal_014();

-- Existing RLS checks the visible lifecycle phase, but a plain MVCC read is not a late-append fence.
-- For typed sources lock the current snapshot row before inserting child data; a concurrent phase
-- transition either waits for this insert or wins first, causing the fresh-state check to reject.
CREATE FUNCTION sources.guard_typed_child_stage_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE actual text; expected text;
BEGIN
 IF current_user<>'coaequo_app' THEN RETURN NEW; END IF;
 SELECT s.state INTO actual FROM sources.snapshot s WHERE s.tenant_id=NEW.tenant_id AND s.id=NEW.snapshot_id
   AND s.source_system IS NOT NULL FOR SHARE;
 IF NOT FOUND THEN RETURN NEW; END IF; -- Keep the existing RLS/FK behaviour exactly for V1.
 expected:=CASE WHEN TG_TABLE_NAME='field_profile' THEN 'Profiling' ELSE 'Importing' END;
 IF actual IS DISTINCT FROM expected THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_snapshot_child_stage_invalid';
 END IF;
 RETURN NEW;
END
$fn$;
DO $typed_children$
DECLARE tab text;
BEGIN
 FOREACH tab IN ARRAY ARRAY['schema_field','source_record','rejected_row','field_profile'] LOOP
   EXECUTE format('CREATE TRIGGER guard_typed_child_stage_014 BEFORE INSERT ON sources.%I FOR EACH ROW EXECUTE FUNCTION sources.guard_typed_child_stage_014()',tab);
 END LOOP;
END
$typed_children$;

-- Nonblocking raw-role gate avoids acquiring a tenant/membership/account lock behind a plan row.
CREATE FUNCTION review.try_lock_bundle_engineer(tid uuid,actor uuid) RETURNS bool
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
BEGIN
 IF tid IS NULL OR tid IS DISTINCT FROM access.scoped_tenant() OR actor IS NULL THEN RETURN false; END IF;
 PERFORM 1 FROM access.tenant t JOIN access.membership m ON m.tenant_id=t.id JOIN access.account a ON a.id=m.actor_id
 WHERE t.id=tid AND t.status='Active' AND m.actor_id=actor AND m.enabled AND 'Engineer'=ANY(m.roles) AND a.status='Active'
 FOR SHARE OF t,m,a NOWAIT;
 RETURN FOUND AND access.actor_has_role(tid,actor,'Engineer');
EXCEPTION WHEN lock_not_available THEN RETURN false;
END
$fn$;
REVOKE ALL ON FUNCTION review.try_lock_bundle_engineer(uuid,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION review.try_lock_bundle_engineer(uuid,uuid) TO coaequo_app;
-- Read-only semantic verification serializes with policy activation and role/account revocation.
-- Call before source-admission and plan locks; no mutation authority or extra table grants.
CREATE FUNCTION review.lock_bundle_reader(tid uuid,actor uuid,required_role text) RETURNS bool
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
BEGIN
 IF tid IS NULL OR tid IS DISTINCT FROM access.scoped_tenant() OR actor IS NULL
    OR required_role IS NULL OR required_role NOT IN ('Engineer','Steward','Auditor','Approver','Operator')
 THEN RETURN false; END IF;
 PERFORM 1 FROM access.tenant t JOIN access.membership m ON m.tenant_id=t.id JOIN access.account a ON a.id=m.actor_id
 WHERE t.id=tid AND t.status='Active' AND m.actor_id=actor AND m.enabled AND required_role=ANY(m.roles) AND a.status='Active'
 FOR SHARE OF t,m,a;
 RETURN FOUND AND access.actor_has_role(tid,actor,required_role);
END
$fn$;
REVOKE ALL ON FUNCTION review.lock_bundle_reader(uuid,uuid,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION review.lock_bundle_reader(uuid,uuid,text) TO coaequo_app;
CREATE FUNCTION execution.bundle_policy_current(tid uuid,pid uuid,rev bigint,digest text) RETURNS bool
LANGUAGE sql STABLE SET search_path=pg_catalog AS $fn$
 SELECT EXISTS(SELECT 1 FROM review.business_policy_current c JOIN review.business_policy_revision r
  ON r.tenant_id=c.tenant_id AND r.revision=c.revision AND r.id=c.revision_id
  WHERE c.tenant_id=tid AND r.id=pid AND r.revision=rev AND r.content_hash=digest)
$fn$;

CREATE OR REPLACE FUNCTION execution.guard_plan_input_shape() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF TG_OP='UPDATE' AND NEW.plan_shape IS DISTINCT FROM OLD.plan_shape THEN
  RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='plan_shape_immutable'; END IF;
 IF TG_OP='INSERT' AND NEW.plan_shape=2 THEN
  IF NEW.state<>'Draft' OR NEW.version<>1 OR NEW.bundle_member_count IS NULL OR NEW.bundle_manifest_hash IS NULL
    OR NEW.typed_contract IS NULL OR NEW.content_hash IS NOT NULL
    OR (current_user='coaequo_app' AND NOT review.try_lock_bundle_engineer(NEW.tenant_id,NEW.created_by))
    OR NOT execution.bundle_policy_current(NEW.tenant_id,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest)
    OR NOT EXISTS(SELECT 1 FROM sources.system_connection c WHERE c.tenant_id=NEW.tenant_id AND c.id=NEW.target_connection_id
       AND c.kind='LearnerSimulator' AND c.target_namespace=NEW.target_namespace)
  THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_plan_admission_invalid'; END IF;
 END IF;
 IF TG_OP='INSERT' AND NEW.plan_shape=1 AND EXISTS(SELECT 1 FROM sources.snapshot s
   WHERE s.tenant_id=NEW.tenant_id AND s.id=NEW.snapshot_id AND s.source_system IS NOT NULL)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='typed_snapshot_requires_v2'; END IF;
 RETURN NEW;
END
$fn$;


CREATE FUNCTION execution.guard_bundle_member_current_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE p record;
BEGIN
 IF NOT pg_try_advisory_xact_lock(hashtextextended('source-import:'||NEW.tenant_id::text,0))
 THEN RAISE EXCEPTION USING ERRCODE='55P03',MESSAGE='source_admission_busy'; END IF;
 SELECT * INTO p FROM execution.migration_plan WHERE tenant_id=NEW.tenant_id AND id=NEW.plan_id FOR SHARE;
 IF NOT FOUND OR p.plan_shape<>2 OR p.state<>'Draft' OR p.version<>1 OR p.bundle_member_count IS NULL
  OR (current_user='coaequo_app' AND NOT review.try_lock_bundle_engineer(NEW.tenant_id,p.created_by))
  OR (SELECT count(*) FROM execution.plan_input_member m WHERE m.tenant_id=NEW.tenant_id AND m.plan_id=NEW.plan_id)>=p.bundle_member_count
  OR NOT EXISTS(SELECT 1 FROM sources.snapshot s WHERE s.tenant_id=NEW.tenant_id AND s.id=NEW.snapshot_id
    AND s.dataset_id=NEW.dataset_id AND s.state='Sealed' AND s.accepted_count=NEW.accepted_rows
    AND s.rejected_count=NEW.rejected_rows AND s.content_length=NEW.content_bytes
    AND NOT EXISTS(SELECT 1 FROM sources.snapshot n WHERE n.tenant_id=s.tenant_id AND n.dataset_id=s.dataset_id
       AND n.state='Sealed' AND n.snapshot_version>s.snapshot_version))
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_input_provenance_invalid'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_member_current_014 BEFORE INSERT ON execution.plan_input_member
 FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_member_current_014();

CREATE FUNCTION execution.bundle_manifest_complete_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE actual int; writes int; rows_total bigint; bytes_total bigint;
BEGIN
 IF NEW.plan_shape=1 THEN RETURN NEW; END IF;
 SELECT count(*)::int,count(*) FILTER(WHERE input_role='write_input')::int,
   coalesce(sum(accepted_rows+rejected_rows),0),coalesce(sum(content_bytes),0)
 INTO actual,writes,rows_total,bytes_total FROM execution.plan_input_member
 WHERE tenant_id=NEW.tenant_id AND plan_id=NEW.id;
 IF actual<>NEW.bundle_member_count OR writes<1 OR rows_total>500 OR bytes_total>4194304
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_manifest_incomplete'; END IF;
 RETURN NEW;
END
$fn$;
CREATE CONSTRAINT TRIGGER bundle_manifest_complete_014 AFTER INSERT ON execution.migration_plan
 DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION execution.bundle_manifest_complete_014();

CREATE FUNCTION execution.guard_bundle_detail_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE actual_state text;
BEGIN
 IF TG_OP<>'INSERT' THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_logical_detail_immutable'; END IF;
 -- SHARE blocks a concurrent seal and, at READ COMMITTED, returns the fresh row after a concurrent seal wins.
 SELECT p.state INTO actual_state FROM execution.migration_plan p WHERE p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id
    AND p.plan_shape=2 FOR SHARE;
 IF actual_state IS DISTINCT FROM 'Validating'
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_detail_requires_validation'; END IF;
 RETURN NEW;
END
$fn$;
DO $fn$
DECLARE tab text;
BEGIN
 FOREACH tab IN ARRAY ARRAY['bundle_item_intent','plan_dependency','bundle_item_resolution','bundle_item_evidence'] LOOP
  EXECUTE format('CREATE TRIGGER bundle_detail_guard BEFORE INSERT OR UPDATE OR DELETE ON execution.%I FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_detail_014()',tab);
 END LOOP;
END
$fn$;
CREATE FUNCTION execution.guard_bundle_item_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE actual_state text;
BEGIN
 IF TG_OP='INSERT' THEN
  IF NEW.plan_shape=2 THEN
   SELECT p.state INTO actual_state FROM execution.migration_plan p WHERE p.tenant_id=NEW.tenant_id AND p.id=NEW.plan_id
     AND p.plan_shape=2 FOR SHARE;
   IF actual_state IS DISTINCT FROM 'Validating'
   THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_item_requires_validation'; END IF;
   -- The immutable canonical source projection is an exact pin even for Held rows and unresolved NULL identity.
   IF NOT EXISTS(SELECT 1 FROM sources.source_record r JOIN sources.snapshot s
     ON s.tenant_id=r.tenant_id AND s.id=r.snapshot_id
     WHERE r.tenant_id=NEW.tenant_id AND r.snapshot_id=NEW.source_snapshot_id AND r.row_number=NEW.source_row
      AND s.state='Sealed' AND r.content_hash=NEW.source_hash AND r.natural_identity IS NOT DISTINCT FROM NEW.identity)
   THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_item_identity_invalid'; END IF;
  END IF;
  RETURN NEW;
 END IF;
 IF OLD.plan_shape=2 THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_item_immutable'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF; RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_item_014 BEFORE INSERT OR UPDATE OR DELETE ON execution.migration_item
 FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_item_014();



CREATE TABLE execution.bundle_plan_manifest (
 tenant_id uuid NOT NULL,plan_id uuid NOT NULL,plan_shape integer NOT NULL DEFAULT 2 CHECK(plan_shape=2),
 contract text NOT NULL CHECK(contract='coaequo-bundle-logical-v1'),
 canonical_bytes bytea NOT NULL CHECK(octet_length(canonical_bytes) BETWEEN 1 AND 8388608),
 digest text NOT NULL CHECK(digest=encode(sha256(canonical_bytes),'hex')),
 PRIMARY KEY(tenant_id,plan_id),
 FOREIGN KEY(tenant_id,plan_id,plan_shape) REFERENCES execution.migration_plan(tenant_id,id,plan_shape)
);
ALTER TABLE execution.bundle_plan_manifest ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.bundle_plan_manifest FORCE ROW LEVEL SECURITY;
CREATE POLICY bundle_manifest_scope ON execution.bundle_plan_manifest TO coaequo_app
 USING(tenant_id=access.scoped_tenant()) WITH CHECK(tenant_id=access.scoped_tenant());
GRANT SELECT,INSERT ON execution.bundle_plan_manifest TO coaequo_app;
CREATE TRIGGER bundle_plan_manifest_guard BEFORE INSERT OR UPDATE OR DELETE ON execution.bundle_plan_manifest
 FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_detail_014();

CREATE FUNCTION execution.bundle_inputs_current_014(tid uuid,pid uuid) RETURNS bool
LANGUAGE sql STABLE SET search_path=pg_catalog AS $fn$
 SELECT NOT EXISTS(SELECT 1 FROM execution.plan_input_member m
  LEFT JOIN sources.snapshot s ON s.tenant_id=m.tenant_id AND s.id=m.snapshot_id
  LEFT JOIN mapping.mapping_definition d ON d.tenant_id=m.tenant_id AND d.id=m.mapping_id
  WHERE m.tenant_id=tid AND m.plan_id=pid AND
  (s.id IS NULL OR s.state<>'Sealed' OR s.content_hash IS DISTINCT FROM m.snapshot_hash OR s.revision IS DISTINCT FROM m.snapshot_revision
   OR s.source_connection_id IS DISTINCT FROM m.source_connection_id OR s.source_system IS DISTINCT FROM m.source_system
   OR s.entity_kind IS DISTINCT FROM m.entity OR s.schema_digest IS DISTINCT FROM m.schema_digest
   OR s.snapshot_version IS DISTINCT FROM m.schema_version OR s.parser_version IS DISTINCT FROM m.parser_version
   OR EXISTS(SELECT 1 FROM sources.snapshot n WHERE n.tenant_id=s.tenant_id AND n.dataset_id=s.dataset_id
       AND n.state='Sealed' AND n.snapshot_version>s.snapshot_version)
   OR (m.input_role='write_input' AND (d.id IS NULL OR d.state<>'Published' OR d.revision<>m.mapping_version OR d.mapping_shape<>2))))
$fn$;
CREATE FUNCTION execution.bundle_validation_complete_014(tid uuid,pid uuid,expected_digest text,
  total_count bigint,eligible_count bigint,held_count bigint,blocked_count bigint,unchanged_count bigint,duplicate_count bigint,rejected_count bigint)
RETURNS bool LANGUAGE sql STABLE SET search_path=pg_catalog AS $fn$
 SELECT EXISTS(SELECT 1 FROM execution.bundle_plan_manifest m WHERE m.tenant_id=tid AND m.plan_id=pid AND m.digest=expected_digest)
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid)=total_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Pending')=eligible_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Held')=held_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Blocked')=blocked_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Unchanged')=unchanged_count
 AND (SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Duplicate')=duplicate_count
 AND NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state='Candidate')
 AND (SELECT coalesce(sum(rejected_rows),0) FROM execution.plan_input_member WHERE tenant_id=tid AND plan_id=pid AND input_role='write_input')=rejected_count
 AND NOT EXISTS(SELECT 1 FROM execution.plan_input_member m WHERE m.tenant_id=tid AND m.plan_id=pid AND m.input_role='write_input'
   AND m.accepted_rows<>(SELECT count(*) FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.input_member_id=m.id))
 AND NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.state IN ('Pending','Unchanged')
   AND NOT EXISTS(SELECT 1 FROM execution.bundle_item_intent x WHERE x.tenant_id=tid AND x.plan_id=pid AND x.item_id=i.id))
 AND NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=tid AND i.plan_id=pid AND i.entity='enrollment' AND i.state='Pending'
   AND (SELECT count(*) FROM execution.plan_dependency d JOIN execution.migration_item z
    ON z.tenant_id=d.tenant_id AND z.plan_id=d.plan_id AND z.id=d.parent_item_id
    WHERE d.tenant_id=tid AND d.plan_id=pid AND d.child_item_id=i.id AND d.state='WaitingForParent'
       AND d.reference_type='PlannedItem' AND z.state='Pending')<>2)
$fn$;

CREATE OR REPLACE FUNCTION execution.guard_plan_update() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    IF current_user<>'coaequo_app' THEN RETURN NEW; END IF;

    IF OLD.plan_shape=2 THEN
      IF ROW(NEW.tenant_id,NEW.id,NEW.created_by,NEW.plan_shape,NEW.snapshot_id,NEW.mapping_id,NEW.mapping_version,NEW.parent_plan_id,
       NEW.target_connection_id,NEW.target_namespace,NEW.namespace_id,NEW.target_contract,NEW.target_atomic,NEW.target_keyed,NEW.target_retention_seconds,
       NEW.snapshot_hash,NEW.mapping_hash,NEW.policy_version,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest,
       NEW.bundle_member_count,NEW.bundle_manifest_hash,NEW.typed_contract,NEW.typed_atomic,NEW.typed_parent_atomic,NEW.typed_keyed,
       NEW.typed_retention_seconds,NEW.typed_writable_kinds,NEW.created_at)
       IS DISTINCT FROM ROW(OLD.tenant_id,OLD.id,OLD.created_by,OLD.plan_shape,OLD.snapshot_id,OLD.mapping_id,OLD.mapping_version,OLD.parent_plan_id,
       OLD.target_connection_id,OLD.target_namespace,OLD.namespace_id,OLD.target_contract,OLD.target_atomic,OLD.target_keyed,OLD.target_retention_seconds,
       OLD.snapshot_hash,OLD.mapping_hash,OLD.policy_version,OLD.business_policy_revision_id,OLD.business_policy_revision,OLD.business_policy_digest,
       OLD.bundle_member_count,OLD.bundle_manifest_hash,OLD.typed_contract,OLD.typed_atomic,OLD.typed_parent_atomic,OLD.typed_keyed,
       OLD.typed_retention_seconds,OLD.typed_writable_kinds,OLD.created_at) OR NEW.version<>OLD.version+1 OR OLD.state='Validated'
      THEN RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='bundle_plan_scope_immutable'; END IF;
      IF NOT ((OLD.state='Draft' AND NEW.state='Validating') OR
       (OLD.state='Validating' AND NEW.state='Validating' AND NEW.validation_token IS DISTINCT FROM OLD.validation_token
        AND OLD.updated_at<clock_timestamp()-interval '2 minutes') OR
       (OLD.state='Validating' AND NEW.state IN ('Draft','Validated')))
      THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_state_transition_invalid'; END IF;
      IF NEW.state IN ('Validating','Validated') THEN
       IF NOT review.try_lock_bundle_engineer(NEW.tenant_id,CASE WHEN NEW.state='Validated' THEN OLD.validation_actor_id ELSE NEW.validation_actor_id END)
        OR NOT pg_try_advisory_xact_lock(hashtextextended('source-import:'||NEW.tenant_id::text,0))
        OR NOT execution.bundle_policy_current(NEW.tenant_id,NEW.business_policy_revision_id,NEW.business_policy_revision,NEW.business_policy_digest)
        OR NOT execution.bundle_inputs_current_014(NEW.tenant_id,NEW.id)
       THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_scope_changed'; END IF;
      END IF;
      IF NEW.state='Validated' AND NOT execution.bundle_validation_complete_014(NEW.tenant_id,NEW.id,NEW.content_hash,
       NEW.total,NEW.eligible,NEW.held,NEW.blocked,NEW.unchanged,NEW.duplicate,NEW.rejected)
      THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_validation_incomplete'; END IF;
      IF NEW.state='Draft' AND EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=NEW.tenant_id AND i.plan_id=NEW.id)
      THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_partial_validation'; END IF;
      RETURN NEW;
    END IF;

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
ALTER TABLE execution.migration_item ADD COLUMN bundle_conflict_case_id uuid,ADD COLUMN bundle_conflict_case_version bigint,
 ADD CONSTRAINT bundle_item_conflict_pin CHECK(
  (plan_shape=1 AND bundle_conflict_case_id IS NULL AND bundle_conflict_case_version IS NULL)
  OR (plan_shape=2 AND ((bundle_conflict_case_id IS NULL AND bundle_conflict_case_version IS NULL)
        OR (bundle_conflict_case_id IS NOT NULL AND bundle_conflict_case_version IS NOT NULL AND bundle_conflict_case_version>0)))),
 ADD FOREIGN KEY(tenant_id,bundle_conflict_case_id) REFERENCES review.conflict_case(tenant_id,id);
CREATE FUNCTION execution.guard_bundle_evidence_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM sources.source_record r WHERE r.tenant_id=NEW.tenant_id AND r.snapshot_id=NEW.snapshot_id
       AND r.row_number=NEW.row_number AND r.content_hash=NEW.record_hash)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_evidence_provenance_invalid'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_evidence_014 BEFORE INSERT ON execution.bundle_item_evidence
 FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_evidence_014();
CREATE FUNCTION execution.guard_bundle_resolution_014() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
 IF NOT EXISTS(SELECT 1 FROM review.conflict_case c JOIN review.conflict_generation g ON g.tenant_id=c.tenant_id AND g.case_id=c.id AND g.id=c.current_generation_id
   JOIN review.conflict_resolution r ON r.tenant_id=g.tenant_id AND r.case_id=g.case_id AND r.generation_id=g.id
   JOIN execution.migration_plan p ON p.tenant_id=c.tenant_id AND p.id=NEW.plan_id
   WHERE c.tenant_id=NEW.tenant_id AND c.id=NEW.case_id AND c.state='Resolved' AND c.version=NEW.case_version
    AND c.current_generation_id=NEW.generation_id AND c.namespace_id=p.namespace_id AND r.id=NEW.receipt_id
    AND r.case_version=c.version AND r.action='KeepSeparate' AND g.policy_revision_id=NEW.policy_revision_id
    AND g.policy_revision=NEW.policy_revision AND g.policy_digest=NEW.policy_digest AND g.evidence_digest=NEW.evidence_digest)
 THEN RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_resolution_invalid'; END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_resolution_014 BEFORE INSERT ON execution.bundle_item_resolution
 FOR EACH ROW EXECUTE FUNCTION execution.guard_bundle_resolution_014();
