using System.Data.Common;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

using PayLedger.Core.Idempotency;

namespace PayLedger.IntegrationTests.Support;

// Runs a callback once, when a request opens its next connection after saving a new idempotency claim. A test can act
// there as if the request held its claim and waited for the database.
public sealed class AfterClaimHook : DbConnectionInterceptor, ISaveChangesInterceptor
{
    private Func<Task>? _callback;
    private volatile bool _claimSaving;
    private volatile bool _claimSaved;

    public void Arm(Func<Task> callback) => _callback = callback;

    public ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        _claimSaving = _callback is not null
            && eventData.Context!.ChangeTracker.Entries<IdempotencyRecord>().Any(e => e.State == EntityState.Added);
        return ValueTask.FromResult(result);
    }

    public ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (_claimSaving)
        {
            _claimSaving = false;
            _claimSaved = true;
        }

        return ValueTask.FromResult(result);
    }

    public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        if (_claimSaved && Interlocked.Exchange(ref _callback, null) is { } callback)
        {
            _claimSaved = false;
            await callback();
        }

        return await base.ConnectionOpeningAsync(connection, eventData, result, cancellationToken);
    }
}