\getenv db POSTGRES_DB
SELECT :'db' || '_runtime' AS runtime_role \gset
GRANT SELECT, INSERT, UPDATE ON yui."AspNetUsers" TO :"runtime_role";
GRANT SELECT, INSERT ON yui."AspNetRoles", yui."AspNetUserRoles" TO :"runtime_role";
GRANT SELECT ON yui."AspNetRoleClaims", yui."AspNetUserClaims", yui."AspNetUserLogins", yui."AspNetUserTokens" TO :"runtime_role";
GRANT SELECT, INSERT ON yui."Customers", yui."Accounts" TO :"runtime_role";
GRANT UPDATE ("FirstName", "LastName") ON yui."Customers" TO :"runtime_role";
GRANT UPDATE ("IsActive") ON yui."Accounts" TO :"runtime_role";
