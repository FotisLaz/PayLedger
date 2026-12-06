using System.Security.Claims;

using AngleSharp.Dom;

using Bunit;
using Bunit.TestDoubles;

using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;

using MudBlazor;
using MudBlazor.Services;

using PayLedger.Web.Api;
using PayLedger.Web.Auth;
using PayLedger.Web.Client.Auth;
using PayLedger.Web.Tests.Auth;
using PayLedger.Web.Tests.Support;
using PayLedger.Web.Transfers;

namespace PayLedger.Web.Tests.Components;

// A signed-in customer in an interactive circuit, with the real typed client talking to StubApi.
public abstract class DashboardContext : BunitContext, IAsyncLifetime
{
    public const string SessionId = "test-session";

    private readonly SessionStore _sessions;

    protected DashboardContext()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();

        _sessions = new SessionStore(new MemoryCache(new MemoryCacheOptions()), TimeProvider.System);
        Services.AddSingleton(_sessions);
        Services.AddSingleton<TimeProvider>(TimeProvider.System);
        Services.AddSingleton(Keys);
        Services.AddScoped<ApiSession>();
        Services.AddScoped<SessionExpiry>();
        Services.AddScoped<ISessionExpiry>(sp => sp.GetRequiredService<SessionExpiry>());
        Services.AddScoped<CircuitConnection>();
        Services.AddScoped(sp => new PayLedgerApiClient(
            new HttpClient(Api) { BaseAddress = new Uri("https://api.test/") }, sp.GetRequiredService<ApiSession>()));

        // Both of these read from the service provider, so they come after every registration.
        Authorization = AddAuthorization();
        Authorization.SetAuthorized("alice");
        Authorization.SetRoles("Customer");
        Authorization.SetClaims(new Claim(SessionClaims.SessionId, SessionId));
        SetRendererInfo(new RendererInfo("Server", isInteractive: true));
    }

    protected StubApi Api { get; } = new();

    protected BunitAuthorizationContext Authorization { get; }

    protected TransferKeyStore Keys { get; } = new(TimeProvider.System);

    protected string Token { get; } = FakeJwt.Create("Customer");

    protected string CurrentUri => Services.GetRequiredService<NavigationManager>().Uri;

    public async ValueTask InitializeAsync() =>
        await _sessions.StoreAsync(SessionStoreTests.Ticket(SessionId, Token, DateTimeOffset.UtcNow.AddHours(1)));

    protected static IElement Button<TComponent>(IRenderedComponent<TComponent> component, string text)
        where TComponent : class, IComponent =>
        component.FindAll("button").Single(b => b.TextContent.Trim() == text);

    protected static IElement TextInput<TComponent>(IRenderedComponent<TComponent> component, string label)
        where TComponent : class, IComponent =>
        component.FindComponents<MudTextField<string>>().Single(f => f.Instance.Label == label).Find("input");
}