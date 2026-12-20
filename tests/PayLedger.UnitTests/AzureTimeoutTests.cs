using System.Globalization;
using System.Text.RegularExpressions;

namespace PayLedger.UnitTests;

// In Azure, SqlClient's Connect Timeout is what waits for a paused database (ADR 0022). These numbers were measured on
// Azure (docs/deploy.md), so a change to the timeouts has to be checked against them.
public partial class AzureTimeoutTests
{
    private static readonly TimeSpan SlowestMeasuredResume = TimeSpan.FromSeconds(61);
    // Measurement 3 (20 December): the token request reached the API 36.6 s after the dashboard sent it.
    private static readonly TimeSpan SlowestMeasuredApiStart = TimeSpan.FromSeconds(37);
    private static readonly TimeSpan IngressRequestLimit = TimeSpan.FromSeconds(240);

    [Fact]
    public void Connect_timeout_covers_one_and_a_half_times_the_slowest_measured_resume()
    {
        Assert.True(
            ConnectTimeout() >= SlowestMeasuredResume * 1.5,
            $"The connect timeout of {ConnectTimeout().TotalSeconds} s doesn't cover 1.5 x {SlowestMeasuredResume.TotalSeconds} s.");
    }

    [Theory]
    [InlineData("apps.bicep")]
    [InlineData("platform.bicep")]
    public void Every_azure_connection_string_uses_the_shared_connect_timeout(string template)
    {
        var connectTimeouts = ConnectTimeoutSetting().Matches(Infra(template)).Select(m => m.Groups[1].Value).ToList();

        Assert.NotEmpty(connectTimeouts);
        Assert.All(connectTimeouts, value => Assert.Equal("${names.sqlConnectTimeoutSeconds}", value));
    }

    [Fact]
    public void Dashboard_login_waits_for_the_api_to_start_and_connect_but_not_past_the_ingress()
    {
        var login = TimeSpan.Parse(LoginTimeoutSetting().Match(Infra("apps.bicep")).Groups[1].Value, CultureInfo.InvariantCulture);

        Assert.True(login >= SlowestMeasuredApiStart + ConnectTimeout(), $"The login timeout of {login} is shorter than an API start plus one connection.");
        Assert.True(login < IngressRequestLimit, $"The login timeout of {login} isn't shorter than the ingress's limit.");
    }

    private static TimeSpan ConnectTimeout() =>
        TimeSpan.FromSeconds(int.Parse(SharedConnectTimeout().Match(Infra("names.bicep")).Groups[1].Value, CultureInfo.InvariantCulture));

    private static string Infra(string file) => File.ReadAllText(Path.Combine(RepositoryRoot(), "infra", file));

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PayLedger.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("PayLedger.slnx wasn't found above the test assembly.");
    }

    [GeneratedRegex(@"var sqlConnectTimeoutSeconds = (\d+)")]
    private static partial Regex SharedConnectTimeout();

    [GeneratedRegex(@"Connect Timeout=([^;']+)")]
    private static partial Regex ConnectTimeoutSetting();

    [GeneratedRegex(@"name: 'Api__LoginTimeout', value: '([0-9:]+)'")]
    private static partial Regex LoginTimeoutSetting();
}