using PayLedger.Core.Users;
using PayLedger.UnitTests.Ledger;

namespace PayLedger.UnitTests.Users;

public class UserTests
{
    private const string Hash = "v1.1.c2FsdA==.aGFzaA==";
    private readonly FixedTimeProvider _time = new();

    [Fact]
    public void Registered_user_has_a_normalized_name_and_the_given_role()
    {
        var user = User.Register("  Alice ", UserRole.Admin, Hash, _time);

        Assert.Equal("alice", user.UserName);
        Assert.Equal(UserRole.Admin, user.Role);
        Assert.Equal(Hash, user.PasswordHash);
        Assert.Equal(FixedTimeProvider.DefaultNow, user.CreatedAt);
        Assert.Equal(7, user.Id.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void User_requires_a_name(string userName)
    {
        Assert.ThrowsAny<ArgumentException>(() => User.Register(userName, UserRole.Customer, Hash, _time));
    }

    [Fact]
    public void User_rejects_a_name_longer_than_the_limit()
    {
        var userName = new string('a', User.MaxUserNameLength + 1);

        Assert.Throws<ArgumentOutOfRangeException>(() => User.Register(userName, UserRole.Customer, Hash, _time));
    }

    [Fact]
    public void User_rejects_an_unknown_role()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => User.Register("alice", (UserRole)99, Hash, _time));
    }

    [Fact]
    public void User_requires_a_password_hash()
    {
        Assert.ThrowsAny<ArgumentException>(() => User.Register("alice", UserRole.Customer, " ", _time));
    }
}