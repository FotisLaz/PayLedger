using PayLedger.Core.Users;

namespace PayLedger.Infrastructure.Users;

public sealed record UserCredentials(Guid Id, string UserName, UserRole Role, string PasswordHash);