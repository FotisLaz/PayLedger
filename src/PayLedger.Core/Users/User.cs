using PayLedger.Core.Ledger;

namespace PayLedger.Core.Users;

public sealed class User
{
    public const int MaxUserNameLength = 50;

    private User()
    {
        UserName = null!;
        PasswordHash = null!;
    }

    private User(Guid id, string userName, UserRole role, string passwordHash, DateTimeOffset createdAt)
    {
        Id = id;
        UserName = userName;
        Role = role;
        PasswordHash = passwordHash;
        CreatedAt = createdAt;
    }

    public Guid Id { get; private set; }

    public string UserName { get; private set; }

    public UserRole Role { get; private set; }

    public string PasswordHash { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static User Register(string userName, UserRole role, string passwordHash, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);

        var normalized = NormalizeUserName(userName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(normalized.Length, MaxUserNameLength, nameof(userName));

        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(nameof(role), role, "Unknown role.");
        }

        var now = UtcClock.Now(timeProvider);
        return new User(Guid.CreateVersion7(now), normalized, role, passwordHash, now);
    }

    public void ChangePasswordHash(string passwordHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);
        PasswordHash = passwordHash;
    }

    public static string NormalizeUserName(string userName) => userName.Trim().ToLowerInvariant();
}