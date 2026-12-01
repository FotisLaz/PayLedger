using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

using PayLedger.Core.Ledger;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class CurrencyConverter() : ValueConverter<Currency, string>(c => c.Code, code => Currency.From(code));