using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;

using PayLedger.Api.Auth;
using PayLedger.Core.Users;
using PayLedger.Infrastructure.Accounts;

namespace PayLedger.Api.Accounts;

public sealed class AccountAccessHandler : AuthorizationHandler<OperationAuthorizationRequirement, AccountDto>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, OperationAuthorizationRequirement requirement, AccountDto resource)
    {
        if (requirement.Name == AccountOperations.Read.Name
            && (context.User.IsInRole(nameof(UserRole.Admin)) || IsOwner(context, resource)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }

    private static bool IsOwner(AuthorizationHandlerContext context, AccountDto account) =>
        account.OwnerId is { } ownerId && context.User.GetUserId() == ownerId;
}