namespace PayLedger.Web.Client.Api;

// Either a value or a problem. StatusCode is null when no usable response came back.
public sealed record ApiResult<T>(T? Value, ApiProblem? Problem, int? StatusCode, bool Replayed, TimeSpan? RetryAfter)
{
    public bool IsUnauthorized => StatusCode == 401;

    public static ApiResult<T> Unavailable() => new(default, ApiProblem.Unavailable(), null, false, null);

    public static ApiResult<T> Unreadable() => new(default, ApiProblem.Unreadable(), null, false, null);

    public static ApiResult<T> SessionEnded() => new(default, ApiProblem.SessionEnded(), 401, false, null);
}