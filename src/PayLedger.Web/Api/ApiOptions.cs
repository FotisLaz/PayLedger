using System.ComponentModel.DataAnnotations;

namespace PayLedger.Web.Api;

public sealed class ApiOptions
{
    public const string SectionName = "Api";
    public const string ResilienceSectionName = "Api:Resilience";

    // How long the API holds an idempotency claim (IdempotencyRecord.Lease in PayLedger.Core). The Web doesn't
    // reference Core, so the value is repeated here and checked against the client's total timeout at startup.
    public static readonly TimeSpan IdempotencyLease = TimeSpan.FromSeconds(30);

    [Required]
    public Uri? BaseUrl { get; init; }

    // Longer where the API's database can be paused: then the first login waits for it to resume. Other calls keep the
    // resilience handler's 15 seconds, because a transfer has to end inside the idempotency lease. The maximum stays
    // under the 240 seconds after which the Azure ingress cuts a request.
    [Range(typeof(TimeSpan), "00:00:01", "00:03:20")]
    public TimeSpan LoginTimeout { get; init; } = TimeSpan.FromSeconds(10);
}