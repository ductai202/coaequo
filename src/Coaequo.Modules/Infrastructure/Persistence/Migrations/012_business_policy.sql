-- S02-T02 synthetic policy metadata only. Existing V1 policy version 3 and all approval history remain untouched.
ALTER TABLE access.membership DROP CONSTRAINT membership_roles_check;
ALTER TABLE access.membership ADD CONSTRAINT membership_roles_check
  CHECK(roles <@ ARRAY['Engineer','Approver','Operator','Auditor','TenantAdmin','Steward']);

CREATE TABLE review.business_policy_revision (
    tenant_id uuid NOT NULL REFERENCES access.tenant(id),
    revision bigint NOT NULL CHECK(revision>0),
    id uuid NOT NULL,
    policy_contract text NOT NULL CHECK(policy_contract='synthetic-br-v1'),
    record_threshold int NOT NULL CHECK(record_threshold BETWEEN 1 AND 100000),
    content_hash text NOT NULL CHECK(content_hash ~ '^[0-9a-f]{64}$'),
    activated_by uuid NOT NULL,
    activation_reason text NOT NULL CHECK(length(activation_reason) BETWEEN 1 AND 256),
    activated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
    PRIMARY KEY(tenant_id,revision),
    UNIQUE(tenant_id,id),
    UNIQUE(tenant_id,revision,id),
    CHECK(content_hash=pg_catalog.encode(pg_catalog.sha256(pg_catalog.convert_to(
        'coaequo-business-policy-v1'||chr(10)||tenant_id::text||chr(10)||revision::text||chr(10)||
        policy_contract||chr(10)||record_threshold::text||chr(10),'UTF8')),'hex'))
);
CREATE TABLE review.business_policy_current (
    tenant_id uuid PRIMARY KEY REFERENCES access.tenant(id),
    revision bigint NOT NULL,
    revision_id uuid NOT NULL,
    FOREIGN KEY(tenant_id,revision,revision_id) REFERENCES review.business_policy_revision(tenant_id,revision,id)
);
ALTER TABLE review.business_policy_revision ENABLE ROW LEVEL SECURITY;
ALTER TABLE review.business_policy_revision FORCE ROW LEVEL SECURITY;
ALTER TABLE review.business_policy_current ENABLE ROW LEVEL SECURITY;
ALTER TABLE review.business_policy_current FORCE ROW LEVEL SECURITY;
CREATE POLICY policy_revision_read ON review.business_policy_revision FOR SELECT TO coaequo_app
 USING(tenant_id=access.scoped_tenant());
CREATE POLICY policy_current_read ON review.business_policy_current FOR SELECT TO coaequo_app
 USING(tenant_id=access.scoped_tenant());
GRANT SELECT ON review.business_policy_revision,review.business_policy_current TO coaequo_app;

CREATE FUNCTION review.guard_business_policy_revision() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
BEGIN
    RAISE EXCEPTION USING ERRCODE='55000',MESSAGE='business_policy_revision_immutable';
END
$fn$;
CREATE TRIGGER guard_business_policy_revision BEFORE UPDATE OR DELETE ON review.business_policy_revision
FOR EACH ROW EXECUTE FUNCTION review.guard_business_policy_revision();

-- Application callers can execute this one scoped write. There is no arbitrary policy content or real production policy
-- bootstrap. The scope is assigned by authenticated Store; its actor parameter has the same app trust boundary as
-- existing actor_has_role commands, not an in-process sandbox. Tenant row serializes initial and subsequent activation;
-- row locks on membership/account serialize revocation with activation. Use NO KEY UPDATE on tenant:
-- later membership-role audit inserts need tenant FK KEY SHARE while holding membership UPDATE.
CREATE FUNCTION review.activate_synthetic_policy(requested_tenant uuid,request_actor uuid,expected_revision bigint,
    proposed_id uuid,proposed_threshold int,why text) RETURNS bigint
LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
DECLARE prior bigint; next_revision bigint; digest text;
BEGIN
    IF requested_tenant IS NULL OR requested_tenant IS DISTINCT FROM access.scoped_tenant()
       OR request_actor IS NULL OR proposed_id IS NULL OR proposed_id='00000000-0000-0000-0000-000000000000'::uuid
       OR expected_revision IS NULL OR expected_revision<0 OR expected_revision>=9223372036854775807
       OR proposed_threshold IS NULL OR proposed_threshold NOT BETWEEN 1 AND 100000
       OR why IS NULL OR length(btrim(why)) NOT BETWEEN 1 AND 256 OR why<>btrim(why) THEN
       RETURN NULL;
    END IF;
    PERFORM 1 FROM access.tenant t JOIN access.membership m ON m.tenant_id=t.id
       JOIN access.account a ON a.id=m.actor_id
      WHERE t.id=requested_tenant AND t.status='Active' AND m.actor_id=request_actor
        AND m.enabled AND 'Steward'=ANY(m.roles) AND a.status='Active'
      FOR NO KEY UPDATE OF t FOR SHARE OF m,a;
    IF NOT FOUND OR NOT access.actor_has_role(requested_tenant,request_actor,'Steward') THEN RETURN NULL; END IF;

    SELECT c.revision INTO prior FROM review.business_policy_current c WHERE c.tenant_id=requested_tenant;
    IF coalesce(prior,0)<>expected_revision THEN RETURN NULL; END IF;
    next_revision:=expected_revision+1;
    digest:=encode(sha256(convert_to('coaequo-business-policy-v1'||chr(10)||requested_tenant::text||chr(10)||
        next_revision::text||chr(10)||'synthetic-br-v1'||chr(10)||proposed_threshold::text||chr(10),'UTF8')),'hex');
    INSERT INTO review.business_policy_revision(tenant_id,revision,id,policy_contract,record_threshold,content_hash,
       activated_by,activation_reason)
    VALUES(requested_tenant,next_revision,proposed_id,'synthetic-br-v1',proposed_threshold,digest,request_actor,why);
    INSERT INTO review.business_policy_current(tenant_id,revision,revision_id)
    VALUES(requested_tenant,next_revision,proposed_id)
    ON CONFLICT(tenant_id) DO UPDATE SET revision=excluded.revision,revision_id=excluded.revision_id;
    INSERT INTO audit.audit_event(tenant_id,id,actor_id,action,subject_id,reason)
    VALUES(requested_tenant,uuidv7(),request_actor,'business_policy.activated',proposed_id,why);
    RETURN next_revision;
END
$fn$;
REVOKE ALL ON FUNCTION review.activate_synthetic_policy(uuid,uuid,bigint,uuid,int,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION review.activate_synthetic_policy(uuid,uuid,bigint,uuid,int,text) TO coaequo_app;

-- Do not let the existing learner link writer's table privileges admit staged V2 candidate links or pins.
-- This changes nothing about V1 writes; T04/T06 must install a reviewed V2 proof-bound writer.
CREATE FUNCTION execution.guard_v2_link_012() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE item_ref uuid;
BEGIN
    IF TG_TABLE_NAME='entity_link' THEN item_ref:=NEW.item_id; ELSE item_ref:=NEW.first_item_id; END IF;
    IF NOT EXISTS(SELECT 1 FROM execution.migration_item i WHERE i.tenant_id=NEW.tenant_id AND i.id=item_ref
        AND i.plan_shape=1 AND i.entity=NEW.entity) THEN
       RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='v2_link_write_not_enabled';
    END IF;
    RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_v2_link_012 BEFORE INSERT OR UPDATE OF tenant_id,item_id,entity ON execution.entity_link
FOR EACH ROW EXECUTE FUNCTION execution.guard_v2_link_012();
CREATE TRIGGER guard_v2_pin_012 BEFORE INSERT OR UPDATE OF tenant_id,first_item_id,entity ON execution.source_identity_pin
FOR EACH ROW EXECUTE FUNCTION execution.guard_v2_link_012();
