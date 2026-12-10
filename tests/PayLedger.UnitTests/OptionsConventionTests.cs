using System.Reflection;

using FakeProvider;

using PayLedger.Api.Auth;
using PayLedger.Infrastructure.Outbox;
using PayLedger.Web.Api;

namespace PayLedger.UnitTests;

public class OptionsConventionTests
{
    private static readonly Assembly[] Assemblies =
    [
        typeof(JwtOptions).Assembly,
        typeof(OutboxOptions).Assembly,
        typeof(ApiOptions).Assembly,
        typeof(FakeProviderOptions).Assembly,
    ];

    // DataAnnotations validation reads every public property. A computed one that throws on an invalid value stops
    // startup before the validation message is reported, so options expose derived values through methods.
    [Fact]
    public void Options_classes_have_only_auto_properties()
    {
        var options = Assemblies
            .SelectMany(a => a.GetTypes())
            .Where(t => t.IsClass && t.Name.EndsWith("Options", StringComparison.Ordinal))
            .ToList();

        Assert.Contains(options, t => t.Name == "OutboxOptions");
        Assert.Contains(options, t => t.Name == "DepositRecoveryOptions");
        Assert.Contains(options, t => t.Name == "ApiOptions");
        Assert.Contains(options, t => t.Name == "FakeProviderOptions");

        var computed = options
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => t.GetField($"<{p.Name}>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance) is null)
                .Select(p => $"{t.Name}.{p.Name}"))
            .ToList();

        Assert.Empty(computed);
    }
}