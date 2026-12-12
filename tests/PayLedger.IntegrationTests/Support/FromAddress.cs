using System.Net;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace PayLedger.IntegrationTests.Support;

public static class FromAddress
{
    // The in-process test server has no connection and so no remote address. This gives every request one, the way
    // Kestrel would.
    public static IServiceCollection AddRemoteAddress(this IServiceCollection services, string address) =>
        services.AddSingleton<IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse(address)));

    private sealed class RemoteAddressFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = address;
                return following(context);
            });
            next(app);
        };
    }
}