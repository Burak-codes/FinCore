using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinCore.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class FinancialEngine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Transactions",
                schema: "yui",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TransactionNumber = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SourceAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    RequesterId = table.Column<Guid>(type: "uuid", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Pending"),
                    FailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    HttpStatus = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    SourceApplied = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    TargetApplied = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    OriginTransactionId = table.Column<long>(type: "bigint", nullable: false, defaultValueSql: "txid_current()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Transactions", x => x.Id);
                    table.CheckConstraint("CK_Transactions_Amount", "\"Amount\" > 0 AND \"Currency\" = 'TRY'");
                    table.CheckConstraint("CK_Transactions_Identifiers", "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid AND \"TransactionNumber\" <> '00000000-0000-0000-0000-000000000000'::uuid");
                    table.CheckConstraint("CK_Transactions_Key", "\"IdempotencyKey\" ~ '^[A-Za-z0-9._:-]{1,128}$' AND \"Fingerprint\" ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("CK_Transactions_Shape", "(\"Type\" = 'Deposit' AND \"SourceAccountId\" IS NULL AND \"TargetAccountId\" IS NOT NULL) OR (\"Type\" = 'Withdrawal' AND \"SourceAccountId\" IS NOT NULL AND \"TargetAccountId\" IS NULL) OR (\"Type\" = 'Transfer' AND \"SourceAccountId\" IS NOT NULL AND \"TargetAccountId\" IS NOT NULL AND \"SourceAccountId\" <> \"TargetAccountId\")");
                    table.CheckConstraint("CK_Transactions_Status", "(\"Status\" = 'Pending' AND \"CompletedAt\" IS NULL AND \"FailureCode\" IS NULL AND \"HttpStatus\" IS NULL) OR (\"Status\" = 'Success' AND \"CompletedAt\" IS NOT NULL AND \"HttpStatus\" IS NOT NULL AND \"CompletedAt\" >= \"CreatedAt\" AND \"HttpStatus\" = 200 AND \"FailureCode\" IS NULL AND \"SourceApplied\" = (\"SourceAccountId\" IS NOT NULL) AND \"TargetApplied\" = (\"TargetAccountId\" IS NOT NULL)) OR (\"Status\" = 'Failed' AND \"CompletedAt\" IS NOT NULL AND \"HttpStatus\" IS NOT NULL AND \"FailureCode\" IS NOT NULL AND \"CompletedAt\" >= \"CreatedAt\" AND \"HttpStatus\" = 409 AND \"FailureCode\" IN ('insufficient_funds','account_inactive','balance_overflow') AND NOT \"SourceApplied\" AND NOT \"TargetApplied\")");
                    table.ForeignKey(
                        name: "FK_Transactions_Accounts_SourceAccountId",
                        column: x => x.SourceAccountId,
                        principalSchema: "yui",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transactions_Accounts_TargetAccountId",
                        column: x => x.TargetAccountId,
                        principalSchema: "yui",
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Transactions_AspNetUsers_RequesterId",
                        column: x => x.RequesterId,
                        principalSchema: "yui",
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_RequesterId_IdempotencyKey",
                schema: "yui",
                table: "Transactions",
                columns: new[] { "RequesterId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_SourceAccountId_CompletedAt",
                schema: "yui",
                table: "Transactions",
                columns: new[] { "SourceAccountId", "CompletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_TargetAccountId_CompletedAt",
                schema: "yui",
                table: "Transactions",
                columns: new[] { "TargetAccountId", "CompletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Transactions_TransactionNumber",
                schema: "yui",
                table: "Transactions",
                column: "TransactionNumber",
                unique: true);
            using var protection = new StreamReader(typeof(FinancialEngine).Assembly.GetManifestResourceStream("Yui.FinancialProtection.sql")!);
            migrationBuilder.Sql(protection.ReadToEnd());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Financial history migration cannot be reversed destructively.");
        }
    }
}
