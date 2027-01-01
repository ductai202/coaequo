-- Additive T05 request-identity receipts. Historical records remain unmodified.
ALTER TABLE execution.bundle_plan_transfer
 ADD COLUMN request_payload_digest text,
 ADD CONSTRAINT bundle_plan_transfer_request_digest_required
 CHECK(request_payload_digest IS NOT NULL AND request_payload_digest ~ '^[0-9a-f]{64}$') NOT VALID;

ALTER TABLE review.bundle_approval_scope
 ADD COLUMN renewal_request_digest text,
 ADD CONSTRAINT bundle_approval_renewal_digest_format
 CHECK(renewal_request_digest IS NULL OR renewal_request_digest ~ '^[0-9a-f]{64}$');

CREATE FUNCTION review.guard_bundle_renewal_request_identity() RETURNS trigger
LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
DECLARE prior_id uuid;
BEGIN
 SELECT supersedes_approval_id INTO prior_id FROM review.approval
 WHERE tenant_id=NEW.tenant_id AND id=NEW.approval_id AND plan_id=NEW.plan_id AND approval_shape=2;
 IF NOT FOUND OR ((prior_id IS NULL) <> (NEW.renewal_request_digest IS NULL)) THEN
   RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='bundle_renewal_request_identity_invalid';
 END IF;
 RETURN NEW;
END
$fn$;
CREATE TRIGGER guard_bundle_renewal_request_identity BEFORE INSERT ON review.bundle_approval_scope
 FOR EACH ROW EXECUTE FUNCTION review.guard_bundle_renewal_request_identity();
