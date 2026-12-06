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
builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddScoped<IHistoryClient, BffHistoryClient>();
builder.Services.AddScoped<ISessionExpiry, BrowserSessionExpiry>();

await builder.Build().RunAsync();