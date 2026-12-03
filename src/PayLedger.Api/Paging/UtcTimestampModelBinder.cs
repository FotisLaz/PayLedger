using System.Globalization;

using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace PayLedger.Api.Paging;

// The default binder reads a timestamp without an offset as server local time. The API is UTC everywhere,
// so "2026-12-01" means midnight UTC and an explicit offset such as "+02:00" is converted to UTC.
public sealed class UtcTimestampModelBinder : IModelBinder
{
    public static bool TryParse(string value, out DateTimeOffset result) =>
        DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out result);

    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        ArgumentNullException.ThrowIfNull(bindingContext);

        var value = bindingContext.ValueProvider.GetValue(bindingContext.ModelName);
        if (value == ValueProviderResult.None)
        {
            return Task.CompletedTask;
        }

        bindingContext.ModelState.SetModelValue(bindingContext.ModelName, value);

        var text = value.FirstValue;
        if (string.IsNullOrEmpty(text))
        {
            return Task.CompletedTask;
        }

        if (TryParse(text, out var timestamp))
        {
            bindingContext.Result = ModelBindingResult.Success(timestamp);
        }
        else
        {
            bindingContext.ModelState.TryAddModelError(bindingContext.ModelName, "The value is not a valid ISO 8601 timestamp.");
        }

        return Task.CompletedTask;
    }
}