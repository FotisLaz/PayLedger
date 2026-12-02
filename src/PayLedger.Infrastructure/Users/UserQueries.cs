using Microsoft.EntityFrameworkCore;

using PayLedger.Core.Users;
using PayLedger.Infrastructure.Persistence;

namespace PayLedger.Infrastructure.Users;

public sealed class UserQueries(PayLedgerDbContext db)
{
    public Task<UserCredentials?> FindCredentialsAsync(string userName, CancellationToken cancellationToken)
    {
        var normalized = User.NormalizeUserName(userName);

        return db.Users.AsNoTracking()
            .Where(u => u.UserName == normalized)
            .Select(u => new UserCredentials(u.Id, u.UserName, u.Role, u.PasswordHash))
            .SingleOrDefaultAsync(cancellationToken);
    }
}