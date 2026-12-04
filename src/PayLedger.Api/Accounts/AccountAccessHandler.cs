using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;

using PayLedger.Api.Auth;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Accounts;

namespace PayLedger.Api.Accounts;

// Admins can read any account for reconciliation, but only the owner can move money out of one or deposit into it.
public sealed class AccountAccessHandler : AuthorizationHandler<OperationAuthorizationRequirement, AccountDto>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, OperationAuthorizationRequirement requirement, AccountDto resource)
    {
        var allowed = requirement.Name switch
        {
            nameof(AccountOperations.Read) => context.User.IsInRole(nameof(UserRole.Admin)) || IsOwner(context, resource),
            nameof(AccountOperations.Debit) or nameof(AccountOperations.Deposit) => IsOwner(context, resource),
            _ => false,
        };

        if (allowed)
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }

    private static bool IsOwner(AuthorizationHandlerContext context, AccountDto account) =>
        account.OwnerId is { } ownerId && context.User.GetUserId() == ownerId;
}