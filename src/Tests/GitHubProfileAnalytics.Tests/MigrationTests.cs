using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.DTOs.Auth;
using GitHubProfileAnalytics.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Testcontainers.PostgreSql;

namespace GitHubProfileAnalytics.Tests;

[Trait("Category", "Integration")]
public sealed class MigrationTests
{
    [Fact]
    public async Task MigrateOnFreshDatabaseSucceeds()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder(
            DatabaseFixture.PostgresImage
        )
            .WithDatabase("testdb")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await postgres.StartAsync();

        await using AppDbContext db = new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(postgres.GetConnectionString())
                .Options
        );

        Exception? exception = await Record.ExceptionAsync(() =>
            db.Database.MigrateAsync()
        );

        Assert.Null(exception);
    }

    [Fact]
    public async Task MigrateIsIdempotent()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder(
            DatabaseFixture.PostgresImage
        )
            .WithDatabase("testdb")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await postgres.StartAsync();

        await using AppDbContext db = new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(postgres.GetConnectionString())
                .Options
        );

        await db.Database.MigrateAsync();
        Exception? exception = await Record.ExceptionAsync(() =>
            db.Database.MigrateAsync()
        );

        Assert.Null(exception);
    }

    [Fact]
    public async Task NoPendingMigrationsAfterMigrate()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder(
            DatabaseFixture.PostgresImage
        )
            .WithDatabase("testdb")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await postgres.StartAsync();

        await using AppDbContext db = new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(postgres.GetConnectionString())
                .Options
        );

        await db.Database.MigrateAsync();

        IEnumerable<string> pending = await db.Database.GetPendingMigrationsAsync();

        Assert.Empty(pending);
    }

    [Fact]
    public async Task RefreshTokensIssuedBeforeHashingKeepWorkingAfterMigration()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder(
            DatabaseFixture.PostgresImage
        )
            .WithDatabase("testdb")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await postgres.StartAsync();

        await using AppDbContext db = new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(postgres.GetConnectionString())
                .Options
        );

        // Schema as deployed before refresh tokens were hashed
        await db.GetService<IMigrator>().MigrateAsync("AddUniqueUserEmailIndex");
        var userId = Guid.NewGuid();
        const string plainToken = "plain+token/issued==by-old-version";
        _ = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Users" ("Id", "Email", "PasswordHash", "CreatedAt")
            VALUES ({userId}, 'old@test.com', 'hash', now());
            INSERT INTO "RefreshTokens" ("Id", "Token", "UserId", "CreatedAt", "ExpiresAt")
            VALUES ({Guid.NewGuid()}, {plainToken}, {userId}, now(), now() + interval '7 days');
            """
        );

        await db.Database.MigrateAsync();

        string stored = await db
            .Database.SqlQuery<string>(
                $"""SELECT "Token" AS "Value" FROM "RefreshTokens" """
            )
            .SingleAsync();
        Assert.NotEqual(plainToken, stored);

        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Jwt:Key"] =
                        "test-jwt-secret-key-that-is-long-enough-for-hmac-sha256",
                    ["Jwt:Issuer"] = "test-issuer",
                    ["Jwt:Audience"] = "test-audience",
                }
            )
            .Build();
        AuthResponse? result = await new AuthService(db, configuration).RefreshAsync(
            plainToken
        );

        Assert.NotNull(result);
    }

    [Fact]
    public async Task DuplicateCacheRowsAreReducedToTheNewest()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder(
            DatabaseFixture.PostgresImage
        )
            .WithDatabase("testdb")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await postgres.StartAsync();

        await using AppDbContext db = new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(postgres.GetConnectionString())
                .Options
        );

        await db.GetService<IMigrator>().MigrateAsync("HashRefreshTokens");
        // "same-time" has two rows with the same age, either may stay.
        _ = await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "ProfileCaches" ("Id", "GitHubUserName", "Data", "CachedAt")
            VALUES
                (gen_random_uuid(), 'duplicated', 'old', '2026-12-01T10:00:00Z'),
                (gen_random_uuid(), 'duplicated', 'newest', '2026-12-01T12:00:00Z'),
                (gen_random_uuid(), 'duplicated', 'middle', '2026-12-01T11:00:00Z'),
                (gen_random_uuid(), 'same-time', 'either', '2026-12-01T10:00:00Z'),
                (gen_random_uuid(), 'same-time', 'either', '2026-12-01T10:00:00Z'),
                (gen_random_uuid(), 'single', 'single', '2026-11-01T10:00:00Z');
            INSERT INTO "AnalyticsCaches" ("Id", "GitHubUserName", "Data", "CachedAt")
            SELECT "Id", "GitHubUserName", "Data", "CachedAt" FROM "ProfileCaches";
            """
        );

        // Looking up the same name repeatedly is normal in the history.
        _ = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "SearchHistories" ("Id", "UserId", "GitHubUserName", "SearchedAt")
            SELECT gen_random_uuid(), {Guid.NewGuid()}, 'duplicated', '2026-12-01T10:00:00Z'
            FROM generate_series(1, 3);
            """
        );

        await db.Database.MigrateAsync();

        (string, string)[] expected =
        [
            ("duplicated", "newest"),
            ("same-time", "either"),
            ("single", "single"),
        ];
        Assert.Equal(
            expected,
            (await db.ProfileCaches.OrderBy(c => c.GitHubUserName).ToListAsync()).Select(
                c => (c.GitHubUserName, c.Data)
            )
        );
        Assert.Equal(
            expected,
            (
                await db.AnalyticsCaches.OrderBy(c => c.GitHubUserName).ToListAsync()
            ).Select(c => (c.GitHubUserName, c.Data))
        );
        Assert.Equal(3, await db.SearchHistories.CountAsync());
    }

    [Fact]
    public async Task ExistingRefreshTokensBecomeFamiliesOfTheirOwn()
    {
        await using PostgreSqlContainer postgres = new PostgreSqlBuilder(
            DatabaseFixture.PostgresImage
        )
            .WithDatabase("testdb")
            .WithUsername("postgres")
            .WithPassword("postgres")
            .Build();
        await postgres.StartAsync();

        await using AppDbContext db = new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(postgres.GetConnectionString())
                .Options
        );

        await db.GetService<IMigrator>().MigrateAsync("AddCacheAndHistoryIndexes");
        var userId = Guid.NewGuid();
        _ = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "Users" ("Id", "Email", "PasswordHash", "CreatedAt")
            VALUES ({userId}, 'old@test.com', 'hash', now());
            """
        );
        await InsertAsPreviousVersionAsync("first");
        await InsertAsPreviousVersionAsync("second");

        await db.Database.MigrateAsync();
        // An instance of the previous version may still be running.
        await InsertAsPreviousVersionAsync("third");

        List<Guid> families = await db
            .RefreshTokens.Select(rt => rt.FamilyId)
            .ToListAsync();
        Assert.Equal(3, families.Count);
        Assert.Equal(3, families.Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, families);

        async Task InsertAsPreviousVersionAsync(string token)
        {
            _ = await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO "RefreshTokens" ("Id", "Token", "UserId", "CreatedAt", "ExpiresAt")
                VALUES ({Guid.NewGuid()}, {token}, {userId}, now(), now() + interval '7 days');
                """
            );
        }
    }
}
