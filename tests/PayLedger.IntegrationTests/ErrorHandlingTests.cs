using System.Net;

namespace PayLedger.IntegrationTests;

[Collection(ApiCollection.Name)]
public class ErrorHandlingTests(ApiFactory factory)
{
    [Fact]
    public async Task Unknown_route_returns_problem_details()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/does-not-exist", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}