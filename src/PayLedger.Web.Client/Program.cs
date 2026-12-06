using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

using MudBlazor.Services;

using PayLedger.Web.Client.Auth;
using PayLedger.Web.Client.History;

var builder = WebAssemblyHostBuilder.CreateDefault(args);

builder.Services.AddMudServices();
builder.Services.AddAuthorizationCore();
builder.Services.AddCascadingAuthenticationState();
// Only the name and role claims arrive here (AddAuthenticationStateSerialization on the server). The session id stays there.
builder.Services.AddAuthenticationStateDeserialization();
// Must stay above the BFF's 15 s total timeout to the API, so a slow API still comes back as the BFF's 502.
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress), Timeout = TimeSpan.FromSeconds(20) });
builder.Services.AddScoped<IHistoryClient, BffHistoryClient>();
builder.Services.AddScoped<ISessionExpiry, BrowserSessionExpiry>();

await builder.Build().RunAsync();