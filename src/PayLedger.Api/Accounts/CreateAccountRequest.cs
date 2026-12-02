using System.ComponentModel.DataAnnotations;

using PayLedger.Api.Validation;
using PayLedger.Core.Ledger;

namespace PayLedger.Api.Accounts;

public sealed record CreateAccountRequest(
    [Required, MaxLength(Account.MaxNameLength)] string Name,
    [Required, CurrencyCode] string Currency);