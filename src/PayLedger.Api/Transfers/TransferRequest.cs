using System.ComponentModel.DataAnnotations;

using PayLedger.Api.Validation;

namespace PayLedger.Api.Transfers;

public sealed record TransferRequest(
    [Required] Guid? SourceAccountId,
    [Required] Guid? DestinationAccountId,
    [Required, Range(typeof(long), "1", "9223372036854775807")] long? Amount,
    [Required, CurrencyCode] string Currency) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (SourceAccountId is not null && SourceAccountId == DestinationAccountId)
        {
            yield return new ValidationResult(
                "The destination account must differ from the source account.", [nameof(DestinationAccountId)]);
        }
    }
}