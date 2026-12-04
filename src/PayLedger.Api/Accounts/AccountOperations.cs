using Microsoft.AspNetCore.Authorization.Infrastructure;

namespace PayLedger.Api.Accounts;

public static class AccountOperations
{
    public static readonly OperationAuthorizationRequirement Read = new() { Name = nameof(Read) };

    public static readonly OperationAuthorizationRequirement Debit = new() { Name = nameof(Debit) };

    public static readonly OperationAuthorizationRequirement Deposit = new() { Name = nameof(Deposit) };
}