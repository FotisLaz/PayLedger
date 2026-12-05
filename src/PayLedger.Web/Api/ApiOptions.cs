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
}