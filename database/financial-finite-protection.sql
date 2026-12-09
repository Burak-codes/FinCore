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
