using Microsoft.EntityFrameworkCore;

namespace PayLedger.Infrastructure.Persistence;

public sealed class PayLedgerDbContext(DbContextOptions<PayLedgerDbContext> options) : DbContext(options);