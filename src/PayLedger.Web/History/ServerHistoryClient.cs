using PayLedger.Web.Api;
using PayLedger.Web.Client.Api;
using PayLedger.Web.Client.History;

namespace PayLedger.Web.History;

// The account page on the server (prerender or circuit) and the BFF both read through this. It calls the API directly,
// never the BFF over HTTP.
public sealed class ServerHistoryClient(PayLedgerApiClient api) : IHistoryClient
{
    public Task<ApiResult<Account>> GetAccountAsync(Guid accountId, CancellationToken cancellationToken) =>
        api.GetAccountAsync(accountId, cancellationToken);

    public Task<ApiResult<HistoryPage>> GetHistoryAsync(Guid accountId, string? cursor, int limit, CancellationToken cancellationToken) =>
        api.GetHistoryAsync(accountId, cursor, limit, cancellationToken);
}