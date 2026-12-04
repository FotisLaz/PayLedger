using System.ComponentModel.DataAnnotations;

using PayLedger.Api.Validation;

namespace PayLedger.Api.Deposits;

public sealed record DepositRequest(
    [Required] Guid? AccountId,
    [Required, Range(typeof(long), "1", "9223372036854775807")] long? Amount,
    [Required, CurrencyCode] string Currency);