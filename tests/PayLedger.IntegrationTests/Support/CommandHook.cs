using System.Data.Common;

using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PayLedger.IntegrationTests.Support;

// Runs a callback once, right after the first SQL command that matches, so a test can change the
// database between two statements of the code under test.
public sealed class CommandHook : DbCommandInterceptor
{
    private Func<string, bool>? _matches;
    private Func<Task>? _callback;

    public void Arm(Func<string, bool> matches, Func<Task> callback)
    {
        _callback = callback;
        _matches = matches;
    }

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (_matches is { } matches && matches(command.CommandText) && Interlocked.Exchange(ref _callback, null) is { } callback)
        {
            _matches = null;
            await callback();
        }

        return await base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
    }
}