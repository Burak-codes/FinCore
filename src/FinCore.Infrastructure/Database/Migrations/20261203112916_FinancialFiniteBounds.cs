using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FinCore.Infrastructure.Database.Migrations
{
    /// <inheritdoc />
    public partial class FinancialFiniteBounds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Transactions_Amount",
                schema: "yui",
                table: "Transactions");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Accounts_Balance",
                schema: "yui",
                table: "Accounts");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Transactions_Amount",
                schema: "yui",
                table: "Transactions",
                sql: "\"Amount\" > 0 AND \"Amount\" <= 9999999999999999.99 AND \"Currency\" = 'TRY'");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Accounts_Balance",
                schema: "yui",
                table: "Accounts",
                sql: "\"Balance\" >= 0 AND \"Balance\" <= 9999999999999999.99");
            using var protection = new StreamReader(typeof(FinancialFiniteBounds).Assembly.GetManifestResourceStream("Yui.FinancialFiniteProtection.sql")!);
            migrationBuilder.Sql(protection.ReadToEnd());
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Financial protection cannot be weakened by a Down migration.");
        }
    }
}
