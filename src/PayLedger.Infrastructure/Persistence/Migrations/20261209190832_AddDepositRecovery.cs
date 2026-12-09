using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLedger.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDepositRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextCheckAt",
                table: "Deposits",
                type: "datetimeoffset(7)",
                precision: 7,
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<int>(
                name: "RecoveryChecks",
                table: "Deposits",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Existing deposits are due for recovery from their creation, like new ones.
            migrationBuilder.Sql("UPDATE [Deposits] SET [NextCheckAt] = [CreatedAt];");

            migrationBuilder.CreateIndex(
                name: "IX_Deposits_CreatedAt",
                table: "Deposits",
                column: "CreatedAt")
                .Annotation("SqlServer:Include", new[] { "Amount", "Currency", "Status", "ProviderChargeId" });

            migrationBuilder.CreateIndex(
                name: "IX_Deposits_Recovery",
                table: "Deposits",
                column: "NextCheckAt",
                filter: "[Status] = 'Pending'")
                .Annotation("SqlServer:Include", new[] { "CreatedAt", "RecoveryChecks" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Deposits_CreatedAt",
                table: "Deposits");

            migrationBuilder.DropIndex(
                name: "IX_Deposits_Recovery",
                table: "Deposits");

            migrationBuilder.DropColumn(
                name: "NextCheckAt",
                table: "Deposits");

            migrationBuilder.DropColumn(
                name: "RecoveryChecks",
                table: "Deposits");
        }
    }
}
