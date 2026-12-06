using System.Reflection;
using System.Xml.Linq;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;

using PayLedger.Web.Api;
using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Tests;

public class ArchitectureTests
{
    private static readonly Assembly Web = typeof(PayLedgerApiClient).Assembly;
    private static readonly Assembly Client = typeof(ApiProblem).Assembly;

    [Fact]
    public void Web_references_only_the_Client_project() =>
        Assert.Equal(["PayLedger.Web.Client"], PayLedgerReferences(Web));

    [Fact]
    public void Client_references_no_other_PayLedger_assembly() =>
        Assert.Empty(PayLedgerReferences(Client));

    // Client is downloaded to the browser, so every package it pulls in ships there too.
    [Fact]
    public void Client_package_references_are_exactly_the_approved_ones()
    {
        var project = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "PayLedger.Web.Client", "PayLedger.Web.Client.csproj"));

        var packages = project.Descendants("PackageReference").Select(p => (string)p.Attribute("Include")!).Order(StringComparer.Ordinal);

        Assert.Equal(
            ["Microsoft.AspNetCore.Components.WebAssembly", "Microsoft.AspNetCore.Components.WebAssembly.Authentication", "MudBlazor"],
            packages);
    }

    // A page without either attribute would be reachable by anyone, so forgetting one must fail a test.
    [Fact]
    public void Every_page_states_who_may_open_it()
    {
        var pages = new[] { Web, Client }
            .SelectMany(assembly => assembly.GetTypes())
            .Where(t => t.GetCustomAttributes<RouteAttribute>().Any())
            .ToList();

        Assert.NotEmpty(pages);
        Assert.All(pages, page => Assert.True(
            page.GetCustomAttribute<AuthorizeAttribute>() is not null || page.GetCustomAttribute<AllowAnonymousAttribute>() is not null,
            $"{page.Name} has neither [Authorize] nor [AllowAnonymous]."));
    }

    private static List<string> PayLedgerReferences(Assembly assembly) =>
        [.. assembly.GetReferencedAssemblies().Select(r => r.Name!).Where(name => name.StartsWith("PayLedger.", StringComparison.Ordinal))];

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PayLedger.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("PayLedger.slnx not found above the test output.");
    }
}