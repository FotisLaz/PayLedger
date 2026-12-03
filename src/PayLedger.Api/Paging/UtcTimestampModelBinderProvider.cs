using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace PayLedger.Api.Paging;

public sealed class UtcTimestampModelBinderProvider : IModelBinderProvider
{
    public IModelBinder? GetBinder(ModelBinderProviderContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Metadata.UnderlyingOrModelType == typeof(DateTimeOffset) ? new UtcTimestampModelBinder() : null;
    }
}