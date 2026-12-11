using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Options;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ProviderOptionsTests(ApiFactory factory)
{
    // Without the trailing slash, the relative path "charges" replaces "v1" and every call goes to the wrong URL.
    [Fact]
    public void Provider_base_url_without_a_trailing_slash_stops_startup()
    {
        using var host = factory.WithWebHostBuilder(b => b.UseSetting("Provider:BaseUrl", "http://localhost:8081/v1"));

        var error = Assert.Throws<OptionsValidationException>(() => host.Services);

        Assert.Contains("Provider:BaseUrl", error.Message, StringComparison.Ordinal);
    }
}