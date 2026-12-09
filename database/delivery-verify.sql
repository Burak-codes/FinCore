BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SELECT json_build_object('database',current_database(),'role',current_user,'marker',marker,
 'identityMatches',current_database()='yui_delivery' AND current_user='yui_delivery_runtime' AND marker='yui_delivery-foundation-v1',
 'schemaCreate',has_schema_privilege(current_user,'yui','CREATE'),
 'balanceUpdate',has_column_privilege(current_user,'yui."Accounts"','Balance','UPDATE'),
 'ownerUpdate',has_column_privilege(current_user,'yui."Accounts"','CustomerId','UPDATE'),
 'historyDelete',has_table_privilege(current_user,'yui."Transactions"','DELETE'),
 'flagUpdate',has_column_privilege(current_user,'yui."Transactions"','SourceApplied','UPDATE'),
 'legExecute',has_function_privilege(current_user,'yui.apply_financial_leg(uuid,uuid)','EXECUTE'),
 'privilegedRole',r.rolsuper OR r.rolcreatedb OR r.rolcreaterole OR r.rolreplication OR r.rolbypassrls,
 'migrationMember',pg_has_role(current_user,'yui_delivery_migration','MEMBER'),
 'legOwner',(SELECT pg_get_userbyid(proowner) FROM pg_proc WHERE oid='yui.apply_financial_leg(uuid,uuid)'::regprocedure),
 'publicLegExecute',(SELECT EXISTS(SELECT 1 FROM aclexplode(COALESCE(p.proacl,acldefault('f',p.proowner))) a WHERE a.grantee=0 AND a.privilege_type='EXECUTE') FROM pg_proc p WHERE oid='yui.apply_financial_leg(uuid,uuid)'::regprocedure),
 'legSearchPath',(SELECT proconfig FROM pg_proc WHERE oid='yui.apply_financial_leg(uuid,uuid)'::regprocedure),
 'legSecurityDefiner',(SELECT prosecdef FROM pg_proc WHERE oid='yui.apply_financial_leg(uuid,uuid)'::regprocedure))
FROM yui_environment.identity JOIN pg_roles r ON r.rolname=current_user WHERE database_name=current_database();
WITH account_state AS (
 SELECT a."Balance",COALESCE(m.expected,0) expected FROM yui."Accounts" a
 LEFT JOIN LATERAL (
 SELECT sum(CASE WHEN t."TargetAccountId"=a."Id" THEN t."Amount" ELSE 0 END
 -CASE WHEN t."SourceAccountId"=a."Id" THEN t."Amount" ELSE 0 END) expected
 FROM yui."Transactions" t WHERE t."Status"='Success'
 AND (t."SourceAccountId"=a."Id" OR t."TargetAccountId"=a."Id")) m ON true
)
SELECT json_build_object('accounts',count(*),'actualBalance',COALESCE(sum("Balance"),0)::text,
 'negativeBalances',count(*) FILTER(WHERE "Balance"<0),
 'mismatches',count(*) FILTER(WHERE "Balance"<>expected),
 'difference',COALESCE(sum("Balance"-expected),0)::text,
 'pending',(SELECT count(*) FROM yui."Transactions" WHERE "Status"='Pending'),
 'records',(SELECT count(*) FROM yui."Transactions"),
 'success',(SELECT count(*) FROM yui."Transactions" WHERE "Status"='Success'),
 'failed',(SELECT count(*) FROM yui."Transactions" WHERE "Status"='Failed'))
FROM account_state;
SELECT json_build_object(
 'inflow',COALESCE(sum("Amount") FILTER(WHERE "Status"='Success' AND "Type"='Deposit'),0)::text,
 'outflow',COALESCE(sum("Amount") FILTER(WHERE "Status"='Success' AND "Type"='Withdrawal'),0)::text,
 'internalTransferVolume',COALESCE(sum("Amount") FILTER(WHERE "Status"='Success' AND "Type"='Transfer'),0)::text)
FROM yui."Transactions";
SELECT json_build_object('customers',count(*),'distinctHashes',count(DISTINCT "PasswordHash"),
 'identityHashes',bool_and("PasswordHash" LIKE 'AQAAAA%'))
FROM yui."AspNetUsers" WHERE "UserName" LIKE 'delivery-%';
COMMIT;
