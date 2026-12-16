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
}
