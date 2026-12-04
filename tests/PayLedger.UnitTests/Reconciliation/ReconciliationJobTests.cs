using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using PayLedger.Api.Reconciliation;

namespace PayLedger.UnitTests.Reconciliation;

public class ReconciliationJobTests
{
    [Fact]
    public async Task Job_stops_quietly_when_the_host_shuts_down()
    {
        var logger = new ListLogger<ReconciliationJob>();
        using var services = new ServiceCollection().BuildServiceProvider();
        using var job = new ReconciliationJob(
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ReconciliationOptions { Enabled = true, Interval = TimeSpan.FromMinutes(1) }),
            TimeProvider.System,
            logger);

        await job.StartAsync(TestContext.Current.CancellationToken);
        await job.StopAsync(TestContext.Current.CancellationToken);

        // If StopAsync wins the race with the task that runs ExecuteAsync, that task ends as canceled instead of completed.
        // Either way it must not fault, and nothing may be logged.
        Assert.NotNull(job.ExecuteTask);
        Assert.True(job.ExecuteTask.IsCompleted);
        Assert.False(job.ExecuteTask.IsFaulted);
        Assert.Empty(logger.Entries);
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}