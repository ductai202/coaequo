CREATE TABLE execution.migration_plan (
   tenant_id uuid NOT NULL REFERENCES access.tenant(id),
   id uuid NOT NULL,
   created_by uuid NOT NULL,
   snapshot_id uuid NOT NULL,
   mapping_id uuid NOT NULL,
   mapping_version bigint NOT NULL,
   target_connection_id uuid NOT NULL,
   parent_plan_id uuid,
   target_namespace text NOT NULL,
   namespace_id uuid NOT NULL,
   target_contract text NOT NULL,
   target_atomic boolean NOT NULL,
   target_keyed boolean NOT NULL,
   target_retention_seconds integer NOT NULL,
   snapshot_hash text NOT NULL,
   mapping_hash text NOT NULL,
   policy_version bigint NOT NULL,
   state text NOT NULL DEFAULT 'Draft' CHECK(state IN (
      'Draft','Validating','Validated','AwaitingApproval','Approved','Scheduled','Running',
      'Paused','Parked','Cancelled','Rejected','Completed','NeedsReconciliation')),
   version bigint NOT NULL DEFAULT 1,
   content_hash text,
   validation_token uuid,
   approval_id uuid,
   started_by uuid,
   total bigint NOT NULL DEFAULT 0,
   eligible bigint NOT NULL DEFAULT 0,
   held bigint NOT NULL DEFAULT 0,
   unchanged bigint NOT NULL DEFAULT 0,
   duplicate bigint NOT NULL DEFAULT 0,
   rejected bigint NOT NULL DEFAULT 0,
   created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
   updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
   PRIMARY KEY(tenant_id,id),
   FOREIGN KEY(tenant_id,parent_plan_id) REFERENCES execution.migration_plan(tenant_id,id)
);
CREATE TABLE execution.migration_item (
   tenant_id uuid NOT NULL,
   id uuid NOT NULL,
   plan_id uuid NOT NULL,
   source_row bigint NOT NULL,
   source_hash text NOT NULL,
   identity text,
   payload bytea,
   payload_digest text,
   operation text NOT NULL,
   expected_version bigint,
   state text NOT NULL CHECK(state IN ('Candidate','Pending','Held','Duplicate','Unchanged','Sending','Applied','Unknown','Rejected')),
   reason text,
   sequence bigint NOT NULL DEFAULT 0,
   lease_epoch bigint NOT NULL DEFAULT 0,
   lease_until timestamptz,
   effect_id uuid,
   retry_not_before timestamptz,
   target_id text,
   target_version bigint,
   PRIMARY KEY(tenant_id,id),
   FOREIGN KEY(tenant_id,plan_id) REFERENCES execution.migration_plan(tenant_id,id),
   UNIQUE(tenant_id,plan_id,source_row),
   CHECK(state NOT IN ('Pending','Sending','Applied','Unknown') OR
       (identity IS NOT NULL AND payload IS NOT NULL AND length(payload_digest)=64 AND operation IN ('create','update')))
);
CREATE INDEX item_work_idx ON execution.migration_item(tenant_id,plan_id,state,source_row);
CREATE INDEX item_identity_idx ON execution.migration_item(tenant_id,plan_id,identity,source_row);
CREATE TABLE execution.target_identity_owner (
   tenant_id uuid NOT NULL REFERENCES access.tenant(id),
   namespace_id uuid NOT NULL,
   entity text NOT NULL DEFAULT 'learner' CHECK(entity='learner'),
   identity text NOT NULL,
   active_effect_id uuid,
   version bigint NOT NULL DEFAULT 1,
   PRIMARY KEY(tenant_id,namespace_id,entity,identity)
);
CREATE TABLE execution.target_effect (
   tenant_id uuid NOT NULL,
   id uuid NOT NULL,
   namespace_id uuid NOT NULL,
   entity text NOT NULL DEFAULT 'learner' CHECK(entity='learner'),
   identity text NOT NULL,
   item_id uuid NOT NULL,
   effect_key text NOT NULL,
   payload_digest text NOT NULL,
   operation text NOT NULL,
   expected_version bigint,
   state text NOT NULL CHECK(state IN ('Sending','Unknown','Applied','Rejected','NotDispatched')),
   evidence text,
   created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
   PRIMARY KEY(tenant_id,id),
   FOREIGN KEY(tenant_id,item_id) REFERENCES execution.migration_item(tenant_id,id),
   FOREIGN KEY(tenant_id,namespace_id,entity,identity)
      REFERENCES execution.target_identity_owner(tenant_id,namespace_id,entity,identity),
   UNIQUE (tenant_id,namespace_id,effect_key),
   UNIQUE (tenant_id,namespace_id,entity,identity,id)
);
ALTER TABLE execution.target_identity_owner ADD FOREIGN KEY(tenant_id,namespace_id,entity,identity,active_effect_id)
   REFERENCES execution.target_effect(tenant_id,namespace_id,entity,identity,id);
ALTER TABLE execution.migration_item ADD FOREIGN KEY(tenant_id,effect_id) REFERENCES execution.target_effect(tenant_id,id);

CREATE TABLE execution.write_attempt (
   tenant_id uuid NOT NULL,
   effect_id uuid NOT NULL,
   number bigint NOT NULL,
   lease_epoch bigint NOT NULL,
   state text NOT NULL,
   evidence text,
   happened_at timestamptz NOT NULL DEFAULT clock_timestamp(),
   PRIMARY KEY (tenant_id,effect_id,number),
   FOREIGN KEY (tenant_id,effect_id) REFERENCES execution.target_effect(tenant_id,id)
);
CREATE TABLE execution.admission_slot (
   id integer PRIMARY KEY CHECK (id BETWEEN 1 AND 4),
   tenant_id uuid REFERENCES access.tenant(id),
   namespace_id uuid,
   claim_id uuid,
   lease_until timestamptz,
   CHECK((tenant_id IS NULL) = (claim_id IS NULL))
);
INSERT INTO execution.admission_slot(id) SELECT generate_series(1,4);

CREATE TABLE review.approval (
   tenant_id uuid NOT NULL,
   id uuid NOT NULL,
   plan_id uuid NOT NULL,
   requester_id uuid NOT NULL,
   request_reason text NOT NULL,
   content_hash text NOT NULL,
   reviewer_id uuid,
   decision_reason text,
   state text NOT NULL CHECK(state IN ('Pending','Approved','Rejected')),
   version bigint NOT NULL DEFAULT 1,
   expires_at timestamptz NOT NULL,
   created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
   decided_at timestamptz,
   PRIMARY KEY (tenant_id,id),
   FOREIGN KEY (tenant_id,plan_id) REFERENCES execution.migration_plan(tenant_id,id),
   CHECK(reviewer_id IS NULL OR reviewer_id<>requester_id)
);
CREATE UNIQUE INDEX approval_one_effective ON review.approval(tenant_id,plan_id) WHERE state IN ('Pending','Approved');
ALTER TABLE execution.migration_plan ADD FOREIGN KEY(tenant_id,approval_id) REFERENCES review.approval(tenant_id,id);

DO $policies$
DECLARE item text;
BEGIN
    FOREACH item IN ARRAY ARRAY[
        'execution.migration_plan','execution.migration_item',
        'execution.target_identity_owner','execution.target_effect','execution.write_attempt','review.approval']
    LOOP
        EXECUTE format('ALTER TABLE %s ENABLE ROW LEVEL SECURITY',item);
        EXECUTE format('ALTER TABLE %s FORCE ROW LEVEL SECURITY',item);
        EXECUTE format('CREATE POLICY tenant_scope ON %s TO coaequo_app USING (tenant_id=access.scoped_tenant()) WITH CHECK (tenant_id=access.scoped_tenant())',item);
        EXECUTE format('GRANT SELECT,INSERT,UPDATE ON %s TO coaequo_app',item);
    END LOOP;
END
$policies$;
GRANT DELETE ON execution.migration_item TO coaequo_app;
-- Slot metadata contains no learner identities, data or grants. Only guarded commands can edit it.
CREATE FUNCTION execution.acquire_slot(target uuid,claim uuid,ttl_seconds integer) RETURNS integer
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog
AS $slots$
DECLARE t uuid; picked integer;
BEGIN
   t:=nullif(current_setting('coaequo.tenant_id',true),'')::uuid;
   IF t IS NULL OR target IS NULL OR claim IS NULL OR ttl_seconds NOT BETWEEN 5 AND 120 THEN RETURN NULL; END IF;
   PERFORM pg_advisory_xact_lock(314159,1);
   IF EXISTS(SELECT 1 FROM execution.admission_slot WHERE lease_until>clock_timestamp()
               AND (tenant_id=t OR namespace_id=target)) THEN RETURN NULL; END IF;
   SELECT id INTO picked FROM execution.admission_slot WHERE claim_id IS NULL OR lease_until<=clock_timestamp()
       ORDER BY id LIMIT 1 FOR UPDATE SKIP LOCKED;
   IF picked IS NOT NULL THEN
      UPDATE execution.admission_slot SET tenant_id=t,namespace_id=target,claim_id=claim,
             lease_until=clock_timestamp()+make_interval(secs=>ttl_seconds) WHERE id=picked;
   END IF;
   RETURN picked;
END
$slots$;
CREATE FUNCTION execution.release_slot(claim uuid) RETURNS void
LANGUAGE sql SECURITY DEFINER SET search_path=pg_catalog
AS $slots$
   UPDATE execution.admission_slot SET tenant_id=NULL,namespace_id=NULL,claim_id=NULL,lease_until=NULL
   WHERE claim_id=claim AND tenant_id=nullif(current_setting('coaequo.tenant_id',true),'')::uuid
$slots$;
REVOKE ALL ON FUNCTION execution.acquire_slot(uuid,uuid,integer),execution.release_slot(uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION execution.acquire_slot(uuid,uuid,integer),execution.release_slot(uuid) TO coaequo_app;

CREATE VIEW platform.job_status AS
SELECT id,tenant_id,state AS status,version,created_at,updated_at FROM execution.migration_plan;
GRANT SELECT ON platform.job_status TO coaequo_platform;
CREATE FUNCTION platform.park_job(job uuid,actor uuid,expected bigint,why text,audit_id uuid) RETURNS bigint
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog
AS $park$
DECLARE updated bigint; scoped_tenant uuid;
BEGIN
   IF NOT EXISTS (SELECT 1 FROM platform.platform_grant g JOIN access.account a ON a.id=g.actor_id
        WHERE g.actor_id=actor AND g.enabled AND a.status='Active')
     OR length(why) NOT BETWEEN 1 AND 256 THEN RETURN NULL; END IF;
   UPDATE execution.migration_plan SET state='Parked',version=version+1,updated_at=clock_timestamp()
      WHERE id=job AND version=expected AND state IN ('Scheduled','Running','Paused')
      RETURNING tenant_id,version INTO scoped_tenant,updated;
   IF updated IS NOT NULL THEN
      INSERT INTO platform.lifecycle_audit(id,actor_id,tenant_id,subject_id,action,reason)
      VALUES (audit_id,actor,scoped_tenant,job,'job.park',why);
   END IF;
   RETURN updated;
END
$park$;
REVOKE ALL ON FUNCTION platform.park_job(uuid,uuid,bigint,text,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.park_job(uuid,uuid,bigint,text,uuid) TO coaequo_platform;
