START TRANSACTION;
CREATE TABLE yui."Transactions" (
    "Id" uuid NOT NULL,
    "TransactionNumber" uuid NOT NULL,
    "Type" character varying(16) NOT NULL,
    "SourceAccountId" uuid,
    "TargetAccountId" uuid,
    "Amount" numeric(18,2) NOT NULL,
    "Currency" character varying(3) NOT NULL,
    "RequesterId" uuid NOT NULL,
    "IdempotencyKey" character varying(128) NOT NULL,
    "Fingerprint" character varying(64) NOT NULL,
    "Status" character varying(16) NOT NULL DEFAULT 'Pending',
    "FailureCode" character varying(64),
    "HttpStatus" integer,
    "CreatedAt" timestamp with time zone NOT NULL,
    "CompletedAt" timestamp with time zone,
    "SourceApplied" boolean NOT NULL DEFAULT FALSE,
    "TargetApplied" boolean NOT NULL DEFAULT FALSE,
    "OriginTransactionId" bigint NOT NULL DEFAULT (txid_current()),
    CONSTRAINT "PK_Transactions" PRIMARY KEY ("Id"),
    CONSTRAINT "CK_Transactions_Amount" CHECK ("Amount" > 0 AND "Currency" = 'TRY'),
    CONSTRAINT "CK_Transactions_Identifiers" CHECK ("Id" <> '00000000-0000-0000-0000-000000000000'::uuid AND "TransactionNumber" <> '00000000-0000-0000-0000-000000000000'::uuid),
    CONSTRAINT "CK_Transactions_Key" CHECK ("IdempotencyKey" ~ '^[A-Za-z0-9._:-]{1,128}$' AND "Fingerprint" ~ '^[0-9a-f]{64}$'),
    CONSTRAINT "CK_Transactions_Shape" CHECK (("Type" = 'Deposit' AND "SourceAccountId" IS NULL AND "TargetAccountId" IS NOT NULL) OR ("Type" = 'Withdrawal' AND "SourceAccountId" IS NOT NULL AND "TargetAccountId" IS NULL) OR ("Type" = 'Transfer' AND "SourceAccountId" IS NOT NULL AND "TargetAccountId" IS NOT NULL AND "SourceAccountId" <> "TargetAccountId")),
    CONSTRAINT "CK_Transactions_Status" CHECK (("Status" = 'Pending' AND "CompletedAt" IS NULL AND "FailureCode" IS NULL AND "HttpStatus" IS NULL) OR ("Status" = 'Success' AND "CompletedAt" IS NOT NULL AND "HttpStatus" IS NOT NULL AND "CompletedAt" >= "CreatedAt" AND "HttpStatus" = 200 AND "FailureCode" IS NULL AND "SourceApplied" = ("SourceAccountId" IS NOT NULL) AND "TargetApplied" = ("TargetAccountId" IS NOT NULL)) OR ("Status" = 'Failed' AND "CompletedAt" IS NOT NULL AND "HttpStatus" IS NOT NULL AND "FailureCode" IS NOT NULL AND "CompletedAt" >= "CreatedAt" AND "HttpStatus" = 409 AND "FailureCode" IN ('insufficient_funds','account_inactive','balance_overflow') AND NOT "SourceApplied" AND NOT "TargetApplied")),
    CONSTRAINT "FK_Transactions_Accounts_SourceAccountId" FOREIGN KEY ("SourceAccountId") REFERENCES yui."Accounts" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Transactions_Accounts_TargetAccountId" FOREIGN KEY ("TargetAccountId") REFERENCES yui."Accounts" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Transactions_AspNetUsers_RequesterId" FOREIGN KEY ("RequesterId") REFERENCES yui."AspNetUsers" ("Id") ON DELETE RESTRICT
);

CREATE UNIQUE INDEX "IX_Transactions_RequesterId_IdempotencyKey" ON yui."Transactions" ("RequesterId", "IdempotencyKey");

CREATE INDEX "IX_Transactions_SourceAccountId_CompletedAt" ON yui."Transactions" ("SourceAccountId", "CompletedAt");

CREATE INDEX "IX_Transactions_TargetAccountId_CompletedAt" ON yui."Transactions" ("TargetAccountId", "CompletedAt");

CREATE UNIQUE INDEX "IX_Transactions_TransactionNumber" ON yui."Transactions" ("TransactionNumber");

-- Owned by the dedicated schema migration role; never by runtime.
-- Reserve keys before account locks without taking early FK KEY SHARE locks that
-- would deadlock when concurrent requests subsequently upgrade to FOR UPDATE.
ALTER TABLE yui."Transactions" ALTER CONSTRAINT "FK_Transactions_Accounts_SourceAccountId" DEFERRABLE INITIALLY DEFERRED;
ALTER TABLE yui."Transactions" ALTER CONSTRAINT "FK_Transactions_Accounts_TargetAccountId" DEFERRABLE INITIALLY DEFERRED;
CREATE FUNCTION yui.protect_financial_record() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, yui AS $body$
BEGIN
    IF TG_OP = 'DELETE' THEN
        RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Financial records cannot be deleted';
    END IF;
    IF OLD."Status" <> 'Pending' OR OLD."OriginTransactionId" <> txid_current() THEN
        RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Terminal financial record is immutable';
    END IF;
    IF ROW(NEW."Id",NEW."TransactionNumber",NEW."Type",NEW."SourceAccountId",NEW."TargetAccountId",
           NEW."Amount",NEW."Currency",NEW."RequesterId",NEW."IdempotencyKey",NEW."Fingerprint",NEW."CreatedAt",NEW."OriginTransactionId")
       IS DISTINCT FROM
       ROW(OLD."Id",OLD."TransactionNumber",OLD."Type",OLD."SourceAccountId",OLD."TargetAccountId",
           OLD."Amount",OLD."Currency",OLD."RequesterId",OLD."IdempotencyKey",OLD."Fingerprint",OLD."CreatedAt",OLD."OriginTransactionId") THEN
        RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Financial identity is immutable';
    END IF;
    RETURN NEW;
END
$body$;
CREATE TRIGGER protect_financial_record BEFORE UPDATE OR DELETE ON yui."Transactions"
FOR EACH ROW EXECUTE FUNCTION yui.protect_financial_record();

CREATE FUNCTION yui.require_terminal_financial_record() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, yui AS $body$
BEGIN
    IF EXISTS (SELECT 1 FROM yui."Transactions" WHERE "Id" = NEW."Id" AND "Status" = 'Pending') THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Pending financial records cannot commit';
    END IF;
    RETURN NULL;
END
$body$;
CREATE CONSTRAINT TRIGGER require_terminal_financial_record
AFTER INSERT OR UPDATE ON yui."Transactions" DEFERRABLE INITIALLY DEFERRED
FOR EACH ROW EXECUTE FUNCTION yui.require_terminal_financial_record();

-- No arbitrary balance value/delta is accepted. One pending record authorizes each leg once,
-- only inside its creating DB transaction. Caller must already hold all account locks in UUID order.
CREATE FUNCTION yui.apply_financial_leg(record_id uuid, account_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, yui AS $body$
DECLARE
    movement yui."Transactions"%ROWTYPE;
    account yui."Accounts"%ROWTYPE;
BEGIN
    SELECT * INTO STRICT movement FROM yui."Transactions" WHERE "Id" = record_id FOR UPDATE;
    IF movement."Status" <> 'Pending' OR movement."OriginTransactionId" <> txid_current() THEN
        RAISE EXCEPTION USING ERRCODE = '55000', MESSAGE = 'Invalid financial write boundary';
    END IF;
    SELECT * INTO STRICT account FROM yui."Accounts" WHERE "Id" = account_id FOR UPDATE;
    IF NOT account."IsActive" OR account."Currency" <> 'TRY' THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Invalid financial account';
    END IF;
    IF account_id = movement."SourceAccountId" AND NOT movement."SourceApplied" AND account."Balance" >= movement."Amount" THEN
        UPDATE yui."Accounts" SET "Balance" = "Balance" - movement."Amount" WHERE "Id" = account_id;
        UPDATE yui."Transactions" SET "SourceApplied" = true WHERE "Id" = record_id;
    ELSIF account_id = movement."TargetAccountId" AND NOT movement."TargetApplied"
          AND account."Balance" <= 9999999999999999.99 - movement."Amount" THEN
        UPDATE yui."Accounts" SET "Balance" = "Balance" + movement."Amount" WHERE "Id" = account_id;
        UPDATE yui."Transactions" SET "TargetApplied" = true WHERE "Id" = record_id;
    ELSE
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Invalid or duplicate financial leg';
    END IF;
END
$body$;

REVOKE ALL ON FUNCTION yui.apply_financial_leg(uuid,uuid), yui.protect_financial_record(), yui.require_terminal_financial_record() FROM PUBLIC;
DO $grants$
DECLARE runtime_role text := current_database() || '_runtime';
BEGIN
    IF current_database() NOT IN ('yui_dev','yui_test','yui_delivery') OR current_user <> current_database() || '_migration' THEN
        RAISE EXCEPTION 'Refusing non-YUI migration target';
    END IF;
    EXECUTE format('GRANT SELECT ON yui."Transactions" TO %I', runtime_role);
    EXECUTE format('GRANT INSERT ("Id","TransactionNumber","Type","SourceAccountId","TargetAccountId","Amount","Currency","RequesterId","IdempotencyKey","Fingerprint","CreatedAt") ON yui."Transactions" TO %I', runtime_role);
    EXECUTE format('GRANT UPDATE ("Status","FailureCode","HttpStatus","CompletedAt") ON yui."Transactions" TO %I', runtime_role);
    EXECUTE format('GRANT EXECUTE ON FUNCTION yui.apply_financial_leg(uuid,uuid) TO %I', runtime_role);
END
$grants$;


INSERT INTO yui."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261203111557_FinancialEngine', '10.0.15');

COMMIT;

