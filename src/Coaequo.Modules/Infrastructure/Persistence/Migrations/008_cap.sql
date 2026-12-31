-- CAP v10 PostgreSQL schema. Initialized by the migration job; CAP never receives database CREATE privilege.
CREATE TABLE IF NOT EXISTS cap.published(
 "Id" bigint PRIMARY KEY,
 "Version" varchar(20) NOT NULL,
 "Name" varchar(200) NOT NULL,
 "Content" text,
 "Retries" integer NOT NULL,
 "Added" timestamp NOT NULL,
 "ExpiresAt" timestamp,
 "StatusName" varchar(50) NOT NULL
);
CREATE TABLE IF NOT EXISTS cap.received(
 "Id" bigint PRIMARY KEY,
 "Version" varchar(20) NOT NULL,
 "Name" varchar(200) NOT NULL,
 "Group" varchar(200),
 "Content" text,
 "Retries" integer NOT NULL,
 "Added" timestamp NOT NULL,
 "ExpiresAt" timestamp,
 "StatusName" varchar(50) NOT NULL
);
CREATE TABLE IF NOT EXISTS cap.lock(
 "Key" varchar(128) PRIMARY KEY,
 "Instance" varchar(256),
 "LastLockTime" timestamp NOT NULL
);
CREATE INDEX IF NOT EXISTS "idx_received_ExpiresAt_StatusName" ON cap.received("ExpiresAt","StatusName");
CREATE INDEX IF NOT EXISTS "idx_received_Version_ExpiresAt_StatusName" ON cap.received("Version","ExpiresAt","StatusName");
CREATE INDEX IF NOT EXISTS "idx_published_ExpiresAt_StatusName" ON cap.published("ExpiresAt","StatusName");
ALTER TABLE cap.published OWNER TO coaequo_cap;
ALTER TABLE cap.received OWNER TO coaequo_cap;
ALTER TABLE cap.lock OWNER TO coaequo_cap;
GRANT INSERT,SELECT ON cap.published TO coaequo_app;
