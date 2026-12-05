using System.Data.Common;

using Microsoft.EntityFrameworkCore.Diagnostics;

namespace PayLedger.IntegrationTests.Support;

public sealed class SimulatedDatabaseFailure() : DbException("Simulated database failure.");

// Makes chosen SQL commands, or the commit of a transfer, fail the way a dropped connection would.
public sealed class FaultInjector
{
    private const string TransferWrite = "INSERT INTO [LedgerEntries]";

    private volatile Func<string, bool>? _failCommand;
    private volatile Func<Exception> _exception = () => new SimulatedDatabaseFailure();
    private volatile bool _failOnce;
    private volatile bool _failNextTransferCommit;
    private volatile bool _transferWritten;

    public FaultInjector()
    {
        Interceptors = [new CommandFaults(this), new CommitFaults(this)];
    }

    public IInterceptor[] Interceptors { get; }

    public void FailNextTransferWrite() => FailCommands(sql => sql.Contains(TransferWrite, StringComparison.Ordinal), once: true);

    public void FailCommands(Func<string, bool> predicate, bool once = false, Func<Exception>? exception = null)
    {
        _exception = exception ?? (() => new SimulatedDatabaseFailure());
        _failOnce = once;
        _failCommand = predicate;
    }

    public void FailAfterNextTransferCommit() => _failNextTransferCommit = true;

    public void Clear()
    {
        _failCommand = null;
        _failNextTransferCommit = false;
    }

    private void OnCommand(DbCommand command)
    {
        if (_failCommand is { } fail && fail(command.CommandText))
        {
            if (_failOnce)
            {
                _failCommand = null;
            }

            throw _exception();
        }

        if (command.CommandText.Contains(TransferWrite, StringComparison.Ordinal))
        {
            _transferWritten = true;
        }
    }

    private void OnCommitted()
    {
        if (_transferWritten && _failNextTransferCommit)
        {
            _failNextTransferCommit = false;
            _transferWritten = false;
            throw new SimulatedDatabaseFailure();
        }

        _transferWritten = false;
    }

    private sealed class CommandFaults(FaultInjector injector) : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            injector.OnCommand(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            injector.OnCommand(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class CommitFaults(FaultInjector injector) : DbTransactionInterceptor
    {
        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            injector.OnCommitted();
            return base.TransactionCommittedAsync(transaction, eventData, cancellationToken);
        }
    }
}