using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PayLedger.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnableSnapshotIsolation : Migration
    {
        // Reconciliation reads in one SNAPSHOT transaction. ALTER DATABASE can't run inside a transaction,
        // and Azure SQL already allows snapshot isolation, so the guard makes this a no-op there.
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                IF EXISTS (SELECT 1 FROM sys.databases WHERE database_id = DB_ID() AND snapshot_isolation_state = 0)
                    ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;
                """,
                suppressTransaction: true);
        }

        // Same as the RCSI migration: rolling back a schema migration shouldn't change database-wide isolation settings.
        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
