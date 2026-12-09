START TRANSACTION;
CREATE INDEX "IX_Transactions_CompletedAt_Id" ON yui."Transactions" ("CompletedAt", "Id");

INSERT INTO yui."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261203120514_ReportingDateIndex', '10.0.15');

COMMIT;

