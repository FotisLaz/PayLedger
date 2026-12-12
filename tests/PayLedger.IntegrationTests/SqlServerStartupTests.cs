using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;

using PayLedger.IntegrationTests.Support;

namespace PayLedger.IntegrationTests;

// The containers run a shell script in the SQL Server image instead of SQL Server, so a crash happens on demand.
public class SqlServerStartupTests
{
    // Both outputs are from CI: run 48985121704, attempts 1 and 2.
    private const string SecurityServiceCrash = """
        This program has encountered a fatal error and cannot continue running at Sat Dec 12 14:25:21 2026
                 Reason: 0x00000002
        """;

    private const string SecurityServiceTimeout = """
        ** ERROR: [AppLoader] Failed to load LSA: 0xc0070102
        AppLoader: Exiting with status=0xc0070102
        This program has encountered a fatal error and cannot continue running at Sat Dec 12 14:31:56 2026
                 Reason: 0x00000006
        """;

    private readonly List<string> _reported = [];
    private int _built;

    [Theory]
    [InlineData(SecurityServiceCrash, "0x00000002")]
    [InlineData(SecurityServiceTimeout, "0x00000006")]
    public async Task Sql_server_that_crashes_while_starting_is_replaced_by_a_fresh_container(string output, string reason)
    {
        await using var container = await StartAsync(number => number == 1 ? Exits(output) : Starts());

        Assert.Equal(TestcontainersStates.Running, container.State);
        Assert.Equal(2, _built);
        Assert.Equal([$"SQL Server crashed while starting: collection Outbox, attempt 1 of 3, reason {reason}."], _reported);
    }

    [Fact]
    public async Task Sql_server_that_crashes_three_times_fails_the_fixture()
    {
        var error = await Assert.ThrowsAsync<ContainerNotRunningException>(() => StartAsync(_ => Exits(SecurityServiceCrash)));

        Assert.Contains("Reason: 0x00000002", error.Message, StringComparison.Ordinal);
        Assert.Equal(3, _built);
        Assert.Equal(["attempt 1 of 3", "attempt 2 of 3", "attempt 3 of 3"], _reported.Select(line => line.Split(", ")[1]));
    }

    [Fact]
    public async Task Container_that_stops_for_another_reason_is_not_retried()
    {
        await Assert.ThrowsAsync<ContainerNotRunningException>(() => StartAsync(_ => Exits("The SQL Server End-User License Agreement must be accepted.")));

        Assert.Equal(1, _built);
        Assert.Empty(_reported);
    }

    private static string Exits(string output) => $"cat >&2 <<'END'\n{output}\nEND\nexit 1";

    private static string Starts() => "echo started; sleep 300";

    private Task<IContainer> StartAsync(Func<int, string> script) => SqlServerStartup.StartAsync(
        () => new ContainerBuilder(SqlServerStartup.Image)
            .WithEntrypoint("/bin/sh", "-c")
            .WithCommand(script(++_built))
            .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("started"))
            .Build(),
        "Outbox",
        _reported.Add,
        TestContext.Current.CancellationToken);
}