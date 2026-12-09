START TRANSACTION;
ALTER TABLE yui."Transactions" DROP CONSTRAINT "CK_Transactions_Amount";

ALTER TABLE yui."Accounts" DROP CONSTRAINT "CK_Accounts_Balance";

ALTER TABLE yui."Transactions" ADD CONSTRAINT "CK_Transactions_Amount" CHECK ("Amount" > 0 AND "Amount" <= 9999999999999999.99 AND "Currency" = 'TRY');

ALTER TABLE yui."Accounts" ADD CONSTRAINT "CK_Accounts_Balance" CHECK ("Balance" >= 0 AND "Balance" <= 9999999999999999.99);

-- Every account begins at zero even when inserted directly by runtime.
CREATE FUNCTION yui.require_zero_opening_balance() RETURNS trigger
LANGUAGE plpgsql SET search_path = pg_catalog, yui AS $body$
BEGIN
    IF NEW."Balance" <> 0 THEN
        RAISE EXCEPTION USING ERRCODE = '23514', MESSAGE = 'Account opening balance must be zero';
    END IF;
    RETURN NEW;
END
$body$;
CREATE TRIGGER require_zero_opening_balance BEFORE INSERT ON yui."Accounts"
FOR EACH ROW EXECUTE FUNCTION yui.require_zero_opening_balance();
REVOKE ALL ON FUNCTION yui.require_zero_opening_balance() FROM PUBLIC;


INSERT INTO yui."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261203112916_FinancialFiniteBounds', '10.0.15');

COMMIT;

