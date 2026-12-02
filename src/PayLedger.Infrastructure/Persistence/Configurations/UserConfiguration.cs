using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

using PayLedger.Core.Users;

namespace PayLedger.Infrastructure.Persistence.Configurations;

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> builder)
    {
        builder.ToTable("Users");

        builder.HasKey(u => u.Id);
        builder.Property(u => u.Id).ValueGeneratedNever();
        builder.Property(u => u.UserName).HasMaxLength(User.MaxUserNameLength);
        builder.HasIndex(u => u.UserName).IsUnique();
        builder.Property(u => u.Role).HasConversion<string>().HasMaxLength(16).IsUnicode(false);
        builder.Property(u => u.PasswordHash).HasMaxLength(128).IsUnicode(false);
        builder.Property(u => u.CreatedAt).HasPrecision(7);
    }
}