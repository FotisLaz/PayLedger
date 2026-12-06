using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Api;

public sealed record AccountPage(IReadOnlyList<Account> Items, string? NextCursor);