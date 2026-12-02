using System.ComponentModel.DataAnnotations;

using PayLedger.Core.Ledger;

namespace PayLedger.Api.Validation;

// Delegates to Currency.From so the API and the domain agree on what a valid code is.
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class CurrencyCodeAttribute : ValidationAttribute
{
    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
        {
            return ValidationResult.Success;
        }

        try
        {
            Currency.From(value as string ?? string.Empty);
            return ValidationResult.Success;
        }
        catch (ArgumentException)
        {
            return new ValidationResult(
                $"{validationContext.DisplayName} must be a three-letter uppercase ISO 4217 code.",
                validationContext.MemberName is { } member ? [member] : null);
        }
    }
}