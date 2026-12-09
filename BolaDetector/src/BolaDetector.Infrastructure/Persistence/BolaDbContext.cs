using BolaDetector.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
namespace BolaDetector.Infrastructure;

public sealed class BolaDbContext(DbContextOptions<BolaDbContext> options) : IdentityDbContext<IdentityUser>(options)
{
    internal DbSet<ProjectEntity> Projects => Set<ProjectEntity>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.HasCharSet("utf8mb4").UseCollation("utf8mb4_0900_ai_ci");
        ConfigureIdentityKeys(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(BolaDbContext).Assembly);
    }

    private static void ConfigureIdentityKeys(ModelBuilder builder)
    {
        builder.Entity<IdentityUser>().Property(user => user.Id).HasMaxLength(255);
        builder.Entity<IdentityUser>().Property(user => user.LockoutEnd).HasColumnType("datetime(6)").HasPrecision(6);
        builder.Entity<IdentityRole>().Property(role => role.Id).HasMaxLength(255);
        builder.Entity<IdentityUserClaim<string>>().Property(claim => claim.UserId).HasMaxLength(255);
        builder.Entity<IdentityRoleClaim<string>>().Property(claim => claim.RoleId).HasMaxLength(255);

        builder.Entity<IdentityUserLogin<string>>(login =>
        {
            login.Property(row => row.LoginProvider).HasMaxLength(255);
            login.Property(row => row.ProviderKey).HasMaxLength(255);
            login.Property(row => row.UserId).HasMaxLength(255);
        });
        builder.Entity<IdentityUserRole<string>>(role =>
        {
            role.Property(row => row.UserId).HasMaxLength(255);
            role.Property(row => row.RoleId).HasMaxLength(255);
        });
        builder.Entity<IdentityUserToken<string>>(token =>
        {
            token.Property(row => row.UserId).HasMaxLength(255);
            token.Property(row => row.LoginProvider).HasMaxLength(255);
            token.Property(row => row.Name).HasMaxLength(255);
        });
    }
}
