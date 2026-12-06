using PayLedger.Web.Client.Api;

namespace PayLedger.Web.Tests.Api;

public class ApiProblemTests
{
    [Fact]
    public void Problem_details_keep_title_detail_trace_id_and_field_errors()
    {
        var problem = ApiProblem.Parse(400, """
            {"title":"One or more validation errors occurred.","detail":"Check the amount.","status":400,
             "traceId":"4bf92f3577b34da6a3ce929d0e0e4736","errors":{"Amount":["The field Amount must be between 1 and 9223372036854775807."]}}
            """);

        Assert.Equal("One or more validation errors occurred.", problem.Title);
        Assert.Equal("Check the amount.", problem.Detail);
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", problem.TraceId);
        Assert.Equal(["The field Amount must be between 1 and 9223372036854775807."], problem.Errors["Amount"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Bad gateway</html>")]
    [InlineData("""{"message":"no title"}""")]
    public void Body_that_is_not_problem_details_gets_a_plain_title(string body)
    {
        var problem = ApiProblem.Parse(502, body);

        Assert.Equal("The PayLedger API answered 502.", problem.Title);
        Assert.Null(problem.Detail);
    }
}