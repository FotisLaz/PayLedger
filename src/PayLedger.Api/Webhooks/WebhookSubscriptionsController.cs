using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Outbox;
using PayLedger.Core.Users;
using PayLedger.Core.Webhooks;
using PayLedger.Infrastructure.Persistence;
using PayLedger.Infrastructure.Webhooks;

namespace PayLedger.Api.Webhooks;

[ApiController]
[Route(Route)]
[Authorize(Roles = nameof(UserRole.Admin))]
public sealed class WebhookSubscriptionsController(
    PayLedgerDbContext db,
    SubscriberUrlPolicy urlPolicy,
    TimeProvider timeProvider) : ControllerBase
{
    public const string Route = "api/v1/webhook-subscriptions";

    [HttpPost]
    [ProducesResponseType<WebhookSubscriptionCreatedResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Create(CreateWebhookSubscriptionRequest request, CancellationToken cancellationToken)
    {
        Uri.TryCreate(request.Url, UriKind.Absolute, out var url);
        if (urlPolicy.Check(url) is { } reason)
        {
            ModelState.AddModelError(nameof(request.Url), reason);
            return ValidationProblem(ModelState);
        }

        var subscription = WebhookSubscription.Create(url!, WebhookSubscription.GenerateSecret(), timeProvider);
        db.WebhookSubscriptions.Add(subscription);
        await db.SaveChangesAsync(cancellationToken);

        return StatusCode(
            StatusCodes.Status201Created,
            new WebhookSubscriptionCreatedResponse(subscription.Id, subscription.Url, subscription.Secret, subscription.CreatedAt));
    }

    // Deactivates rather than deletes, because deliveries keep pointing at the subscription. Pending deliveries that no
    // dispatcher holds are cancelled in the same transaction. A claimed one may already be on the wire, so it is left
    // to record its real outcome; if that attempt fails, the next claim sees the inactive subscription and cancels it.
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken) =>
        await db.Database.CreateExecutionStrategy().ExecuteAsync(ct => DeactivateAsync(id, ct), cancellationToken) ? NoContent() : NotFound();

    private async Task<bool> DeactivateAsync(Guid id, CancellationToken cancellationToken)
    {
        db.ChangeTracker.Clear();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var subscription = await db.WebhookSubscriptions.SingleOrDefaultAsync(s => s.Id == id, cancellationToken);
        if (subscription is null)
        {
            return false;
        }

        subscription.Deactivate(timeProvider);
        await db.SaveChangesAsync(cancellationToken);

        var now = timeProvider.GetUtcNow();
        await db.WebhookDeliveries
            .Where(d => d.SubscriptionId == id && d.Status == WebhookDeliveryStatus.Pending && d.LockToken == null)
            .ExecuteUpdateAsync(
                set => set
                    .SetProperty(d => d.Status, WebhookDeliveryStatus.Cancelled)
                    .SetProperty(d => d.CompletedAt, now),
                cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}