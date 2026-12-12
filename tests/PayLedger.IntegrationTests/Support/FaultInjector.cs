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
    private volatile Func<string, Exception?>? _onExecuted;
    private volatile Func<Exception?>? _onCommitted;
    private volatile Func<Exception?>? _onConnect;

    public FaultInjector()
    {
        Interceptors = [new CommandFaults(this), new CommitFaults(this), new ConnectionFaults(this)];
    }

    public IInterceptor[] Interceptors { get; }

    // How many faults were thrown, so a test can't pass because its fault never happened.
    public int Fired { get; private set; }

    public void FailNextTransferWrite() => FailCommands(sql => sql.Contains(TransferWrite, StringComparison.Ordinal), once: true);

    public void FailCommands(Func<string, bool> predicate, bool once = false, Func<Exception>? exception = null)
    {
        _exception = exception ?? (() => new SimulatedDatabaseFailure());
        _failOnce = once;
        _failCommand = predicate;
    }

    public void FailAfterNextTransferCommit() => _failNextTransferCommit = true;

    // The first matching command runs, and then the connection drops before its answer arrives.
    public void DropAfterCommand(string fragment, Func<Exception> exception)
    {
        _onExecuted = sql =>
        {
            if (!sql.Contains(fragment, StringComparison.Ordinal))
            {
                return null;
            }

            _onExecuted = null;
            return exception();
        };
    }

    // The same for the first commit that follows a matching command.
    public void DropAfterCommitOf(string fragment, Func<Exception> exception)
    {
        _onExecuted = sql =>
        {
            if (sql.Contains(fragment, StringComparison.Ordinal))
            {
                _onExecuted = null;
                _onCommitted = () =>
                {
                    _onCommitted = null;
                    return exception();
                };
            }

            return null;
        };
    }

    // Every attempt to open a connection asks this first. Null lets it through.
    public void OnConnect(Func<Exception?> fault) => _onConnect = fault;

    public void Clear()
    {
        _failCommand = null;
        _failNextTransferCommit = false;
        _onExecuted = null;
        _onCommitted = null;
        _onConnect = null;
    }

    private void OnCommand(DbCommand command)
    {
        if (_failCommand is { } fail && fail(command.CommandText))
        {
            if (_failOnce)
            {
                _failCommand = null;
            }

            Throw(_exception());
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
            Throw(new SimulatedDatabaseFailure());
        }

        _transferWritten = false;
        Throw(_onCommitted?.Invoke());
    }

    private void Throw(Exception? exception)
    {
        if (exception is not null)
        {
            Fired++;
            throw exception;
        }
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

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (injector._onExecuted?.Invoke(command.CommandText) is { } exception)
            {
                result.Dispose();
                injector.Throw(exception);
            }

            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            injector.Throw(injector._onExecuted?.Invoke(command.CommandText));
            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class ConnectionFaults(FaultInjector injector) : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            injector.Throw(injector._onConnect?.Invoke());
            return base.ConnectionOpeningAsync(connection, eventData, result, cancellationToken);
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