using System.Text.RegularExpressions;

using DotNet.Testcontainers.Containers;

namespace PayLedger.IntegrationTests.Support;

// SQL Server 2025's container sometimes crashes while it starts, before our code connects to it
// (docs/postmortems/2026-12-12-sql-server-crash-in-ci.md). A fresh container then usually starts.
public static partial class SqlServerStartup
{
    public const string Image = "mcr.microsoft.com/mssql/server:2025-latest";
    public const int MaxContainers = 3;

    private const string CrashBanner = "This program has encountered a fatal error";

    private static readonly Lock SummaryLock = new();

    // Only a crash is tried again. Anything else, such as a wrong setting, would fail the same way every time.
    public static async Task<TContainer> StartAsync<TContainer>(
        Func<TContainer> build, string collection, Action<string> report, CancellationToken cancellationToken)
        where TContainer : IContainer
    {
        for (var number = 1; ; number++)
        {
            var container = build();
            try
            {
                await container.StartAsync(cancellationToken);
                return container;
            }
            catch (Exception ex)
            {
                await container.DisposeAsync();
                if (!IsCrash(ex))
                {
                    throw;
                }

                report($"SQL Server crashed while starting: collection {collection}, attempt {number} of {MaxContainers}, reason {ReasonOf(ex)}.");
                if (number == MaxContainers)
                {
                    throw;
                }
            }
        }
    }

    // Shows the crash on the page of a CI run that is green in the end. Does nothing outside GitHub Actions.
    public static void ReportToStepSummary(string line)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is not { Length: > 0 } path)
        {
            return;
        }

        // Collections start their containers in parallel.
        lock (SummaryLock)
        {
            File.AppendAllText(path, $"- {line}{Environment.NewLine}");
        }
    }

    private static bool IsCrash(Exception exception) =>
        exception is ContainerNotRunningException && exception.Message.Contains(CrashBanner, StringComparison.Ordinal);

    private static string ReasonOf(Exception exception) =>
        ReasonPattern().Match(exception.Message) is { Success: true } match ? match.Groups[1].Value : "unknown";

    [GeneratedRegex("Reason: (0x[0-9a-fA-F]+)")]
    private static partial Regex ReasonPattern();
}