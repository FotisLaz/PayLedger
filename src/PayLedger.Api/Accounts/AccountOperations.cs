using Microsoft.AspNetCore.Authorization.Infrastructure;

namespace PayLedger.Api.Accounts;

public static class AccountOperations
{
    public static readonly OperationAuthorizationRequirement Read = new() { Name = nameof(Read) };
}