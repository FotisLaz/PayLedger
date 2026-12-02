using PayLedger.Core.Users;

namespace PayLedger.UnitTests.Users;

public class PasswordHasherTests
{
    [Fact]
    public void Correct_password_verifies_against_its_hash()
    {
        var hash = PasswordHasher.Hash("correct horse");

        Assert.True(PasswordHasher.Verify("correct horse", hash));
    }

    [Fact]
    public void Wrong_password_does_not_verify()
    {
        var hash = PasswordHasher.Hash("correct horse");

        Assert.False(PasswordHasher.Verify("battery staple", hash));
    }

    [Fact]
    public void Same_password_hashes_differently_each_time()
    {
        Assert.NotEqual(PasswordHasher.Hash("correct horse"), PasswordHasher.Hash("correct horse"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-hash")]
    [InlineData("v2.600000.c2FsdA==.aGFzaA==")]
    [InlineData("v1.abc.c2FsdA==.aGFzaA==")]
    [InlineData("v1.600000.!!!.aGFzaA==")]
    [InlineData("v1.600000.c2FsdA==.aGFzaA==")]
    public void Malformed_hash_does_not_verify(string hash)
    {
        Assert.False(PasswordHasher.Verify("correct horse", hash));
    }
}