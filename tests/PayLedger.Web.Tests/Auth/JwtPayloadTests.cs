using PayLedger.Web.Auth;
using PayLedger.Web.Tests.Support;

namespace PayLedger.Web.Tests.Auth;

public class JwtPayloadTests
{
    [Fact]
    public void Subject_and_role_are_read_from_the_token()
    {
        var subject = Guid.NewGuid();

        Assert.True(JwtPayload.TryRead(FakeJwt.Create("Admin", subject), out var payload));
        Assert.Equal(new JwtPayload(subject.ToString(), "Admin"), payload);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-token")]
    [InlineData("a.b")]
    [InlineData("a.!!!.c")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.bm90IGpzb24.c")]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjMifQ.c")]
    public void Token_without_a_readable_subject_and_role_is_refused(string token) =>
        Assert.False(JwtPayload.TryRead(token, out _));
}