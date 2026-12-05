using System.Net;
using System.Text.RegularExpressions;

namespace PayLedger.Web.Tests.Host;

public static partial class Browser
{
    public const string UserName = "alice";
    public const string Password = "pw-that-must-not-leak";

    // Like a browser: load the login form, then post it back with the antiforgery token it carried.
    public static async Task<HttpResponseMessage> LogInAsync(this HttpClient browser, string path = "/login", bool withAntiforgeryToken = true)
    {
        var form = await browser.GetStringAsync(path, TestContext.Current.CancellationToken);
        var fields = new Dictionary<string, string>
        {
            ["_handler"] = "login",
            ["Input.UserName"] = UserName,
            ["Input.Password"] = Password,
        };
        if (withAntiforgeryToken)
        {
            fields["__RequestVerificationToken"] = AntiforgeryToken(form);
        }

        return await browser.PostAsync(path, new FormUrlEncodedContent(fields), TestContext.Current.CancellationToken);
    }

    // Decoded, because Razor encodes characters such as the apostrophe in "isn't".
    public static async Task<string> GetHtmlAsync(this HttpClient browser, string path) =>
        WebUtility.HtmlDecode(await browser.GetStringAsync(path, TestContext.Current.CancellationToken));

    public static async Task<string> ReadHtmlAsync(this HttpResponseMessage response) =>
        WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

    public static string AntiforgeryToken(string html) => AntiforgeryField().Match(html).Groups[1].Value;

    public static string PathOf(Uri? location) => new Uri(new Uri("https://localhost"), location!).PathAndQuery;

    [GeneratedRegex("name=\"__RequestVerificationToken\" value=\"([^\"]+)\"")]
    private static partial Regex AntiforgeryField();
}