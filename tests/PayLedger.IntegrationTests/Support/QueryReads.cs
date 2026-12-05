using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using PayLedger.Infrastructure.Persistence;

namespace PayLedger.IntegrationTests.Support;

// SQL Server's own read counts, so a test can tell a seek of the pending rows from a scan of the whole table.
public static class QueryReads
{
    // Logical reads of the latest run of the cached statement whose text contains the fragment.
    public static async Task<long> LastLogicalReadsAsync(this WebApplicationFactory<Program> host, string statementFragment)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.Database
            .SqlQuery<long>($"""
                SELECT TOP (1) qs.last_logical_reads AS [Value]
                FROM sys.dm_exec_query_stats AS qs
                CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS t
                WHERE CHARINDEX({statementFragment}, t.text) > 0
                ORDER BY qs.last_execution_time DESC
                """)
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    public static async Task<long> ClusteredIndexPagesAsync(this WebApplicationFactory<Program> host, string table)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PayLedgerDbContext>();
        return await db.Database
            .SqlQuery<long>($"""
                SELECT SUM(used_page_count) AS [Value]
                FROM sys.dm_db_partition_stats
                WHERE object_id = OBJECT_ID({table}) AND index_id = 1
                """)
            .SingleAsync(TestContext.Current.CancellationToken);
    }
}