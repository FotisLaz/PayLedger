using System.Text;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

using PayLedger.Api.Accounts;

namespace PayLedger.Api.Auth;

public static class AuthServiceCollectionExtensions
{
    public static IServiceCollection AddDemoAuth(this IServiceCollection services)
    {
        services.AddOptions<JwtOptions>()
            .BindConfiguration(JwtOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(
                o => Encoding.UTF8.GetByteCount(o.SigningKey) >= JwtOptions.MinSigningKeyBytes,
                $"{JwtOptions.SectionName}:{nameof(JwtOptions.SigningKey)} must be at least {JwtOptions.MinSigningKeyBytes} bytes.")
            .ValidateOnStart();

        services.AddSingleton<TokenIssuer>();
        services.ConfigureOptions<ConfigureJwtBearerOptions>();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        services.AddAuthorization();
        services.AddSingleton<IAuthorizationHandler, AccountAccessHandler>();

        return services;
    }
}