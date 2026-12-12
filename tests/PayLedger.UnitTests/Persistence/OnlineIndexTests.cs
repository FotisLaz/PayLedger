using System.Reflection;
using System.Text.RegularExpressions;

using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.UnitTests.Persistence;

// Migrations run while the old version still serves requests, and an offline index build locks its table for as long as
// it takes. So an index on a table that already exists is built with ONLINE = ON.
public partial class OnlineIndexTests
{
    private const string Provider = "Microsoft.EntityFrameworkCore.SqlServer";
    private const string OnlineAnnotation = "SqlServer:Online";

    // The last migration before this rule. They ran on local databases only.
    private const string LastExempt = "20261209190832_AddDepositRecovery";

    [Fact]
    public void Migrations_build_indexes_on_existing_tables_online()
    {
        var migrations = typeof(PayLedgerDbContext).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Migration)))
            .Select(t => (Id: t.GetCustomAttribute<MigrationAttribute>()!.Id, Type: t))
            .ToList();

        var offline = migrations
            .Where(m => string.CompareOrdinal(m.Id, LastExempt) > 0)
            .SelectMany(m => OfflineIndexes((Migration)Activator.CreateInstance(m.Type)!).Select(index => $"{m.Id}: {index}"));

        Assert.Contains(migrations, m => m.Id == LastExempt);
        Assert.Empty(offline);
    }

    [Fact]
    public void Rule_reports_an_offline_index_on_an_existing_table()
    {
        Assert.Equal(["IX_Offline", "CREATE INDEX IX_Raw ON [Deposits] ([Amount]);"], OfflineIndexes(new OfflineMigration()));
    }

    [Fact]
    public void Rule_allows_online_indexes_and_indexes_on_a_table_the_migration_creates()
    {
        Assert.Empty(OfflineIndexes(new OnlineMigration()));
    }

    private static List<string> OfflineIndexes(Migration migration)
    {
        migration.ActiveProvider = Provider;
        var created = migration.UpOperations.OfType<CreateTableOperation>().Select(t => t.Name).ToHashSet();

        return
        [
            .. migration.UpOperations.OfType<CreateIndexOperation>()
                .Where(i => !created.Contains(i.Table) && i[OnlineAnnotation] is not true)
                .Select(i => i.Name),
            .. migration.UpOperations.OfType<SqlOperation>()
                .Where(s => CreateIndex().IsMatch(s.Sql) && !Online().IsMatch(s.Sql))
                .Select(s => s.Sql),
        ];
    }

    [GeneratedRegex(@"\bCREATE\s+(UNIQUE\s+)?((NON)?CLUSTERED\s+)?INDEX\b", RegexOptions.IgnoreCase)]
    private static partial Regex CreateIndex();

    [GeneratedRegex(@"\bONLINE\s*=\s*ON\b", RegexOptions.IgnoreCase)]
    private static partial Regex Online();

    private sealed class OfflineMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(name: "IX_Offline", table: "Deposits", column: "Amount");
            migrationBuilder.Sql("CREATE INDEX IX_Raw ON [Deposits] ([Amount]);");
        }
    }

    private sealed class OnlineMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable("Refunds", columns => new { Id = columns.Column<Guid>() });
            migrationBuilder.CreateIndex(name: "IX_New", table: "Refunds", column: "Id");
            migrationBuilder.CreateIndex(name: "IX_Online", table: "Deposits", column: "Amount").Annotation(OnlineAnnotation, true);
            migrationBuilder.Sql("CREATE INDEX IX_Raw ON [Deposits] ([Amount]) WITH (ONLINE = ON);");
        }
    }
}