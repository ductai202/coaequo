-- Run once with distinct migrator credentials; application roles never own schema objects.
DO $roles$
DECLARE name text;
BEGIN
  FOREACH name IN ARRAY ARRAY['coaequo_app','coaequo_identity','coaequo_platform','coaequo_discovery','coaequo_cap']
  LOOP
    IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = name) THEN
      EXECUTE format('CREATE ROLE %I NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS', name);
    END IF;
  END LOOP;
END
$roles$;
CREATE SCHEMA cap AUTHORIZATION coaequo_cap;
GRANT USAGE ON SCHEMA cap TO coaequo_app;
ALTER DEFAULT PRIVILEGES FOR ROLE coaequo_cap IN SCHEMA cap GRANT INSERT,SELECT ON TABLES TO coaequo_app;
CREATE SCHEMA access;
CREATE SCHEMA audit;
CREATE SCHEMA platform;
CREATE SCHEMA execution;
CREATE SCHEMA review;
CREATE SCHEMA reconciliation;

CREATE FUNCTION access.scoped_tenant() RETURNS uuid
LANGUAGE sql STABLE SET search_path = pg_catalog
AS $$ SELECT NULLIF(current_setting('coaequo.tenant_id', true), '')::uuid $$;
REVOKE ALL ON FUNCTION access.scoped_tenant() FROM PUBLIC;
GRANT USAGE ON SCHEMA access TO coaequo_app,coaequo_identity;
GRANT EXECUTE ON FUNCTION access.scoped_tenant() TO coaequo_app;
GRANT USAGE ON SCHEMA audit TO coaequo_app;
GRANT USAGE ON SCHEMA platform TO coaequo_identity,coaequo_platform;
GRANT USAGE ON SCHEMA execution TO coaequo_app,coaequo_discovery;
GRANT USAGE ON SCHEMA review,reconciliation TO coaequo_app;

CREATE TABLE access.tenant (
   id uuid PRIMARY KEY,
   name text NOT NULL,
   status text NOT NULL DEFAULT 'Active' CHECK(status IN ('Active','Suspended')),
   version bigint NOT NULL DEFAULT 1
);
ALTER TABLE access.tenant ENABLE ROW LEVEL SECURITY;
ALTER TABLE access.tenant FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_app ON access.tenant FOR SELECT TO coaequo_app
USING (id=access.scoped_tenant());
CREATE POLICY tenant_identity ON access.tenant FOR SELECT TO coaequo_identity
USING (true);
GRANT SELECT ON access.tenant TO coaequo_app,coaequo_identity;

CREATE TABLE access.account (
   id uuid PRIMARY KEY,
   issuer text NOT NULL,
   subject text NOT NULL,
   display_name text NOT NULL,
   status text NOT NULL DEFAULT 'Active' CHECK(status IN ('Active','Suspended')),
   version bigint NOT NULL DEFAULT 1,
   UNIQUE (issuer, subject)
);
GRANT SELECT ON access.account TO coaequo_identity;

CREATE TABLE access.membership (
   tenant_id uuid NOT NULL REFERENCES access.tenant(id),
   actor_id uuid NOT NULL REFERENCES access.account(id),
   display_name text NOT NULL,
   roles text[] NOT NULL CHECK (roles <@ ARRAY['Engineer','Approver','Operator','Auditor','TenantAdmin']),
   enabled bool NOT NULL DEFAULT true,
   version bigint NOT NULL DEFAULT 1,
   PRIMARY KEY(tenant_id, actor_id)
);
ALTER TABLE access.membership ENABLE ROW LEVEL SECURITY;
ALTER TABLE access.membership FORCE ROW LEVEL SECURITY;
CREATE POLICY membership_app ON access.membership TO coaequo_app
USING (tenant_id=access.scoped_tenant()) WITH CHECK (tenant_id=access.scoped_tenant());
CREATE POLICY membership_identity ON access.membership FOR SELECT TO coaequo_identity USING (true);
GRANT SELECT,UPDATE(roles,enabled,version) ON access.membership TO coaequo_app;
GRANT SELECT ON access.membership TO coaequo_identity;

CREATE FUNCTION access.actor_has_role(tenant uuid,actor uuid,role text) RETURNS boolean
LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog
AS $role$
  SELECT tenant IS NOT NULL AND tenant=access.scoped_tenant() AND EXISTS (
    SELECT 1 FROM access.membership m JOIN access.account a ON a.id=m.actor_id AND a.status='Active'
    JOIN access.tenant t ON t.id=m.tenant_id AND t.status='Active'
    WHERE m.tenant_id=tenant AND m.actor_id=actor AND m.enabled AND role=ANY(m.roles)
  )
$role$;
REVOKE ALL ON FUNCTION access.actor_has_role(uuid,uuid,text) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION access.actor_has_role(uuid,uuid,text) TO coaequo_app;
CREATE TABLE platform.platform_grant(
   actor_id uuid PRIMARY KEY REFERENCES access.account(id),
   enabled bool NOT NULL DEFAULT true,
   version bigint NOT NULL DEFAULT 1
);
GRANT SELECT ON platform.platform_grant TO coaequo_identity;

CREATE TABLE access.session (
   session_hash bytea PRIMARY KEY CHECK (octet_length(session_hash)=32),
   actor_id uuid NOT NULL REFERENCES access.account(id),
   tenant_id uuid,
   platform bool NOT NULL,
   csrf_token text NOT NULL,
   authenticated_at timestamptz,
   created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
   expires_at timestamptz NOT NULL,
   CHECK(platform = (tenant_id IS NULL)),
   FOREIGN KEY(tenant_id,actor_id) REFERENCES access.membership(tenant_id,actor_id)
);
CREATE INDEX session_actor_index ON access.session(actor_id,expires_at);
GRANT SELECT,INSERT,DELETE ON access.session TO coaequo_identity;

CREATE TABLE audit.audit_event (
   tenant_id uuid NOT NULL REFERENCES access.tenant(id),
   id uuid NOT NULL,
   actor_id uuid NOT NULL,
   action text NOT NULL CHECK (length(action) BETWEEN 1 AND 80),
   subject_id uuid NOT NULL,
   reason text CHECK (length(reason) <= 256),
   happened_at timestamptz NOT NULL DEFAULT clock_timestamp(),
   PRIMARY KEY(tenant_id,id)
);
ALTER TABLE audit.audit_event ENABLE ROW LEVEL SECURITY;
ALTER TABLE audit.audit_event FORCE ROW LEVEL SECURITY;
CREATE POLICY audit_app ON audit.audit_event TO coaequo_app
USING (tenant_id=access.scoped_tenant()) WITH CHECK (tenant_id=access.scoped_tenant());
GRANT SELECT,INSERT ON audit.audit_event TO coaequo_app;

CREATE TABLE platform.lifecycle_audit (
   id uuid PRIMARY KEY,
   actor_id uuid NOT NULL,
   tenant_id uuid,
   subject_id uuid NOT NULL,
   action text NOT NULL,
   reason text NOT NULL,
   happened_at timestamptz NOT NULL DEFAULT clock_timestamp()
);
CREATE VIEW platform.tenant_directory AS SELECT id,name,status,version FROM access.tenant;
CREATE VIEW platform.account_directory AS SELECT id,display_name,status,version FROM access.account;
GRANT SELECT ON platform.tenant_directory,platform.account_directory,platform.lifecycle_audit TO coaequo_platform;

CREATE FUNCTION platform.change_status(
  kind text, target uuid, actor uuid, expected bigint, proposed text, why text, audit_id uuid)
RETURNS bigint LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog
AS $body$
DECLARE updated bigint;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM platform.platform_grant g JOIN access.account a ON a.id=g.actor_id
                WHERE g.actor_id=actor AND g.enabled AND a.status='Active') THEN RETURN NULL; END IF;
  IF proposed NOT IN ('Active','Suspended') OR why IS NULL OR length(why) NOT BETWEEN 1 AND 256 THEN RETURN NULL; END IF;
  IF kind='tenant' THEN
    UPDATE access.tenant SET status=proposed,version=version+1 WHERE id=target AND version=expected
    RETURNING version INTO updated;
    IF updated IS NOT NULL AND proposed='Suspended' THEN DELETE FROM access.session WHERE tenant_id=target; END IF;
  ELSIF kind='account' AND target<>actor THEN
    -- Privileged grants are provisioned separately and cannot be suspended via this path.
    IF EXISTS (SELECT 1 FROM platform.platform_grant WHERE actor_id=target AND enabled) THEN RETURN NULL; END IF;
    UPDATE access.account SET status=proposed,version=version+1 WHERE id=target AND version=expected
    RETURNING version INTO updated;
    IF updated IS NOT NULL AND proposed='Suspended' THEN DELETE FROM access.session WHERE actor_id=target; END IF;
  ELSE RETURN NULL; END IF;
  IF updated IS NOT NULL THEN
    INSERT INTO platform.lifecycle_audit(id,actor_id,tenant_id,subject_id,action,reason)
    VALUES (audit_id,actor,CASE WHEN kind='tenant' THEN target ELSE NULL END,target,kind||'.'||proposed,why);
  END IF;
  RETURN updated;
END
$body$;
REVOKE ALL ON FUNCTION platform.change_status(text,uuid,uuid,bigint,text,text,uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION platform.change_status(text,uuid,uuid,bigint,text,text,uuid) TO coaequo_platform;

CREATE TABLE execution.work_discovery(
  tenant_id uuid NOT NULL REFERENCES access.tenant(id),
  kind text NOT NULL CHECK(kind IN ('import','execute','reconcile')),
  oldest_ready timestamptz NOT NULL DEFAULT clock_timestamp(),
  PRIMARY KEY (tenant_id,kind)
);
CREATE INDEX work_discovery_oldest ON execution.work_discovery(oldest_ready,tenant_id,kind);
ALTER TABLE execution.work_discovery ENABLE ROW LEVEL SECURITY;
ALTER TABLE execution.work_discovery FORCE ROW LEVEL SECURITY;
CREATE POLICY work_discovery_app ON execution.work_discovery TO coaequo_app
USING (tenant_id=access.scoped_tenant()) WITH CHECK (tenant_id=access.scoped_tenant());
CREATE POLICY work_discovery_scheduler ON execution.work_discovery FOR SELECT TO coaequo_discovery USING(true);
GRANT SELECT,INSERT,UPDATE,DELETE ON execution.work_discovery TO coaequo_app;
GRANT SELECT ON execution.work_discovery TO coaequo_discovery;
