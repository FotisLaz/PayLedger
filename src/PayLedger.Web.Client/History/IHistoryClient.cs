using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Client.History;

// What the account page reads. On the server it goes straight to the API with the session's token. In WebAssembly it
// goes to the Web app's BFF with the session cookie, and the Web app adds the token there.
public interface IHistoryClient
{
    Task<ApiResult<Account>> GetAccountAsync(Guid accountId, CancellationToken cancellationToken);

    Task<ApiResult<HistoryPage>> GetHistoryAsync(Guid accountId, string? cursor, int limit, CancellationToken cancellationToken);
}