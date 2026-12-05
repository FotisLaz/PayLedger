using System.Reflection;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

using PayLedger.Web.Api;

namespace PayLedger.Web.Tests;

public class ArchitectureTests
{
    private static readonly Assembly Web = typeof(PayLedgerApiClient).Assembly;

    [Fact]
    public void Web_does_not_reference_other_PayLedger_assemblies() =>
        Assert.DoesNotContain(Web.GetReferencedAssemblies(), r => r.Name!.StartsWith("PayLedger.", StringComparison.Ordinal));

    // A page without either attribute would be reachable by anyone, so forgetting one must fail a test.
    [Fact]
    public void Every_page_states_who_may_open_it()
    {
        var pages = Web.GetTypes().Where(t => t.GetCustomAttributes<RouteAttribute>().Any()).ToList();

        Assert.NotEmpty(pages);
        Assert.All(pages, page => Assert.True(
            page.GetCustomAttribute<AuthorizeAttribute>() is not null || page.GetCustomAttribute<AllowAnonymousAttribute>() is not null,
            $"{page.Name} has neither [Authorize] nor [AllowAnonymous]."));
    }
}