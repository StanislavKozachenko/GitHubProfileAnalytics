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

        // The default is for instances still running the previous version, which do
        // not know the column. A token they issue starts a family of its own.
        _ = modelBuilder
            .Entity<RefreshToken>()
            .Property(rt => rt.FamilyId)
            .HasDefaultValueSql("gen_random_uuid()");
        _ = modelBuilder.Entity<RefreshToken>().HasIndex(rt => rt.FamilyId);

        _ = modelBuilder
            .Entity<ProfileCache>()
            .HasIndex(p => p.GitHubUserName)
            .IsUnique();
        _ = modelBuilder
            .Entity<AnalyticsCache>()
            .HasIndex(a => a.GitHubUserName)
            .IsUnique();

        // Covers the filter and the order of the history query.
        _ = modelBuilder
            .Entity<SearchHistory>()
            .HasIndex(h => new { h.UserId, h.SearchedAt });
    }
}
