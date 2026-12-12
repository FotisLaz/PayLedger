using Microsoft.AspNetCore.Components.Server.Circuits;

using MudBlazor.Services;

using PayLedger.Web.Api;
using PayLedger.Web.Auth;
using PayLedger.Web.Bff;
using PayLedger.Web.Components;
using PayLedger.Web.Proxies;
using PayLedger.Web.Telemetry;
using PayLedger.Web.Transfers;

var builder = WebApplication.CreateBuilder(args);

builder.AddWebTelemetry();

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization();
builder.Services.AddMudServices();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTrustedProxies();
builder.Services.AddDashboardAuth();
builder.Services.AddApiClients();
builder.Services.AddSingleton<TransferKeyStore>();
builder.Services.AddScoped<CircuitConnection>();
builder.Services.AddScoped<CircuitHandler>(sp => sp.GetRequiredService<CircuitConnection>());
builder.Services.AddHealthChecks();

var app = builder.Build();

// First, so everything after it sees the browser's address and https instead of the proxy's.
app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Top level, not in a branch: re-executing needs the app's routing, which a UseWhen branch doesn't have.
app.UseStatusCodePagesWithReExecute("/status/{0}", createScopeForStatusCodePages: true);
app.UseWhen(BffEndpoints.IsBffRequest, bff => bff.UseBffResponses());

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapHealthChecks("/health/live");
app.MapLogout();
app.MapBff();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(PayLedger.Web.Client._Imports).Assembly);

await app.RunAsync();