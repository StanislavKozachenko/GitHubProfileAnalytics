using GitHubProfileAnalytics.Domain;
using Microsoft.EntityFrameworkCore;

namespace GitHubProfileAnalytics.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users { get; set; }
    public DbSet<RefreshToken> RefreshTokens { get; set; }
    public DbSet<ProfileCache> ProfileCaches { get; set; }
    public DbSet<AnalyticsCache> AnalyticsCaches { get; set; }
    public DbSet<SearchHistory> SearchHistories { get; set; }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        _ = modelBuilder.Entity<User>().HasIndex(u => u.Email).IsUnique();

        // The column keeps its original name so that instances still running the
        // previous version are not broken while a deployment is in progress.
        _ = modelBuilder
            .Entity<RefreshToken>()
            .Property(rt => rt.TokenHash)
            .HasColumnName("Token");
        _ = modelBuilder.Entity<RefreshToken>().HasIndex(rt => rt.TokenHash).IsUnique();
    }
}
