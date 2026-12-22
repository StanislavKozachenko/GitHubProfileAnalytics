using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.DTOs.Auth;
using GitHubProfileAnalytics.Services.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace GitHubProfileAnalytics.Tests;

[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class AuthServiceTests(DatabaseFixture fixture) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await fixture.TruncateAsync();
    }

    public async Task DisposeAsync()
    {
        await Task.CompletedTask;
    }

    private AppDbContext CreateDbContext()
    {
        return new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(fixture.ConnectionString)
                .Options
        );
    }

    private static IConfiguration CreateConfiguration()
    {
        return new ConfigurationBuilder()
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
    }

    private static async Task<User> SeedUser(
        AppDbContext db,
        string email = "user@test.com",
        string password = "password"
    )
    {
        var user = new User(
            Guid.NewGuid(),
            email,
            BCrypt.Net.BCrypt.HashPassword(password),
            DateTimeOffset.UtcNow
        );
        _ = db.Users.Add(user);
        _ = await db.SaveChangesAsync();
        return user;
    }

    [Fact]
    public async Task RegisterReturnsNullWhenEmailAlreadyExists()
    {
        AppDbContext db = CreateDbContext();
        _ = await SeedUser(db, email: "existing@test.com");
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.RegisterAsync(
            new RegisterRequest("existing@test.com", "pass")
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task RegisterCreatesUserInDatabase()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());

        _ = await sut.RegisterAsync(new RegisterRequest("new@test.com", "pass"));

        _ = Assert.Single(db.Users);
        Assert.Equal("new@test.com", db.Users.Single().Email);
    }

    [Fact]
    public async Task RegisterHashesPasswordBeforeSaving()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());
        const string plainPassword = "mysecretpassword";

        _ = await sut.RegisterAsync(new RegisterRequest("new@test.com", plainPassword));

        string storedHash = db.Users.Single().PasswordHash;
        Assert.NotEqual(plainPassword, storedHash);
        Assert.True(BCrypt.Net.BCrypt.Verify(plainPassword, storedHash));
    }

    [Fact]
    public async Task RegisterReturnsAccessTokenAndRefreshToken()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.RegisterAsync(
            new RegisterRequest("new@test.com", "pass")
        );

        Assert.NotNull(result);
        Assert.NotEmpty(result.AccessToken);
        Assert.NotEmpty(result.RefreshToken);
    }

    [Fact]
    public async Task LoginReturnsNullWhenUserNotFound()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.LoginAsync(
            new LoginRequest("unknown@test.com", "pass")
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task LoginReturnsNullWhenPasswordIsIncorrect()
    {
        AppDbContext db = CreateDbContext();
        _ = await SeedUser(db, email: "user@test.com", password: "correct");
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.LoginAsync(
            new LoginRequest("user@test.com", "wrong")
        );

        Assert.Null(result);
    }

    [Fact]
    public async Task LoginReturnsAccessTokenAndRefreshToken()
    {
        AppDbContext db = CreateDbContext();
        _ = await SeedUser(db, email: "user@test.com", password: "password");
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.LoginAsync(
            new LoginRequest("user@test.com", "password")
        );

        Assert.NotNull(result);
        Assert.NotEmpty(result.AccessToken);
        Assert.NotEmpty(result.RefreshToken);
    }

    [Fact]
    public async Task RefreshWithValidTokenReturnsNewTokenPair()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());
        AuthResponse? auth = await sut.RegisterAsync(
            new RegisterRequest("a@b.com", "pass")
        );

        AuthResponse? result = await sut.RefreshAsync(auth!.RefreshToken);

        Assert.NotNull(result);
        Assert.NotEmpty(result.AccessToken);
        Assert.NotEmpty(result.RefreshToken);
        Assert.NotEqual(auth.RefreshToken, result.RefreshToken);
    }

    [Fact]
    public async Task RefreshRevokesOldToken()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());
        AuthResponse? auth = await sut.RegisterAsync(
            new RegisterRequest("a@b.com", "pass")
        );
        string oldToken = auth!.RefreshToken;

        _ = await sut.RefreshAsync(oldToken);

        await using AppDbContext verify = CreateDbContext();
        RefreshToken revoked = await verify.RefreshTokens.FirstAsync(rt =>
            rt.TokenHash == Sha256Hex(oldToken)
        );
        _ = Assert.NotNull(revoked.RevokedAt);
    }

    [Fact]
    public async Task RefreshWithUnknownTokenReturnsNull()
    {
        var sut = new AuthService(CreateDbContext(), CreateConfiguration());

        AuthResponse? result = await sut.RefreshAsync("nonexistent-token");

        Assert.Null(result);
    }

    [Fact]
    public async Task RefreshWithAlreadyUsedTokenReturnsNull()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());
        AuthResponse? auth = await sut.RegisterAsync(
            new RegisterRequest("a@b.com", "pass")
        );
        string oldToken = auth!.RefreshToken;

        _ = await sut.RefreshAsync(oldToken);
        AuthResponse? result = await sut.RefreshAsync(oldToken);

        Assert.Null(result);
    }

    [Fact]
    public async Task RefreshWithExpiredTokenReturnsNull()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());
        AuthResponse? auth = await sut.RegisterAsync(
            new RegisterRequest("a@b.com", "pass")
        );

        string tokenValue = auth!.RefreshToken;
        RefreshToken original = await db.RefreshTokens.FirstAsync(rt =>
            rt.TokenHash == Sha256Hex(tokenValue)
        );
        _ = db.RefreshTokens.Remove(original);
        _ = db.RefreshTokens.Add(
            new RefreshToken(
                original.Id,
                original.TokenHash,
                original.UserId,
                original.FamilyId,
                original.CreatedAt,
                DateTimeOffset.UtcNow.AddDays(-1)
            )
        );
        _ = await db.SaveChangesAsync();

        AuthResponse? result = await sut.RefreshAsync(tokenValue);

        Assert.Null(result);
    }

    [Fact]
    public async Task AccessTokenContainsEmailClaim()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());
        const string email = "user@test.com";

        AuthResponse? result = await sut.RegisterAsync(
            new RegisterRequest(email, "pass")
        );

        JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(
            result!.AccessToken
        );
        Assert.Contains(jwt.Claims, c => c.Type == ClaimTypes.Email && c.Value == email);
    }

    [Fact]
    public async Task AccessTokenContainsUserIdClaim()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.RegisterAsync(
            new RegisterRequest("user@test.com", "pass")
        );

        string userId = db.Users.Single().Id.ToString();
        JwtSecurityToken jwt = new JwtSecurityTokenHandler().ReadJwtToken(
            result!.AccessToken
        );
        Assert.Contains(jwt.Claims, c =>
            c.Type == ClaimTypes.NameIdentifier && c.Value == userId
        );
    }

    [Fact]
    public async Task RegisterStoresEmailTrimmedAndLowerCased()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());

        _ = await sut.RegisterAsync(new RegisterRequest(" New@Test.COM ", "pass"));

        Assert.Equal("new@test.com", db.Users.Single().Email);
    }

    [Fact]
    public async Task RegisterReturnsNullWhenExistingEmailDiffersOnlyByCase()
    {
        AppDbContext db = CreateDbContext();
        _ = await SeedUser(db, email: "Existing@Test.com");
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.RegisterAsync(
            new RegisterRequest("existing@test.com", "pass")
        );

        Assert.Null(result);
        _ = Assert.Single(db.Users);
    }

    [Fact]
    public async Task RegisterReturnsNullWhenSameEmailIsRegisteredConcurrently()
    {
        // Another request inserts the same email after the existence check
        // of this one has passed, right before its own insert is saved.
        var concurrentInsert = new BeforeFirstSaveInterceptor(async () =>
        {
            await using AppDbContext other = CreateDbContext();
            _ = await SeedUser(other, email: "race@test.com");
        });
        await using AppDbContext db = new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(fixture.ConnectionString)
                .AddInterceptors(concurrentInsert)
                .Options
        );
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? result = await sut.RegisterAsync(
            new RegisterRequest("race@test.com", "pass")
        );

        Assert.Null(result);
        await using AppDbContext verify = CreateDbContext();
        Assert.Equal(1, await verify.Users.CountAsync(u => u.Email == "race@test.com"));
        Assert.False(await verify.RefreshTokens.AnyAsync());
    }

    [Fact]
    public async Task UsersTableRejectsDuplicateEmail()
    {
        AppDbContext db = CreateDbContext();
        _ = await SeedUser(db, email: "dup@test.com");

        await using AppDbContext other = CreateDbContext();
        _ = await Assert.ThrowsAsync<DbUpdateException>(() =>
            SeedUser(other, email: "dup@test.com")
        );
    }

    [Fact]
    public async Task LoginFindsUserStoredWithMixedCaseEmail()
    {
        AppDbContext db = CreateDbContext();
        _ = await SeedUser(db, email: "Legacy@Test.com", password: "password");
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? exact = await sut.LoginAsync(
            new LoginRequest("Legacy@Test.com", "password")
        );
        AuthResponse? lower = await sut.LoginAsync(
            new LoginRequest("legacy@test.com", "password")
        );

        Assert.NotNull(exact);
        Assert.NotNull(lower);
    }

    [Fact]
    public async Task LoginDistinguishesExistingAccountsThatDifferOnlyByEmailCase()
    {
        AppDbContext db = CreateDbContext();
        User upper = await SeedUser(db, email: "Twin@Test.com", password: "first");
        User lower = await SeedUser(db, email: "twin@test.com", password: "second");
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? first = await sut.LoginAsync(
            new LoginRequest("Twin@Test.com", "first")
        );
        AuthResponse? second = await sut.LoginAsync(
            new LoginRequest("twin@test.com", "second")
        );
        AuthResponse? wrong = await sut.LoginAsync(
            new LoginRequest("twin@test.com", "third")
        );

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(wrong);
        Assert.Equal(upper.Id.ToString(), UserIdOf(first));
        Assert.Equal(lower.Id.ToString(), UserIdOf(second));
    }

    [Fact]
    public async Task EmailWildcardCharactersAreMatchedLiterally()
    {
        AppDbContext db = CreateDbContext();
        _ = await SeedUser(db, email: "axb@test.com", password: "password");
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? login = await sut.LoginAsync(
            new LoginRequest("a_b@test.com", "password")
        );
        AuthResponse? register = await sut.RegisterAsync(
            new RegisterRequest("a_b@test.com", "password")
        );

        Assert.Null(login);
        Assert.NotNull(register);
    }

    private static string Sha256Hex(string value)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }

    [Fact]
    public async Task RefreshTokenIsStoredAsHash()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());

        AuthResponse? auth = await sut.RegisterAsync(
            new RegisterRequest("a@b.com", "pass")
        );

        string stored = (await db.RefreshTokens.SingleAsync()).TokenHash;
        Assert.NotEqual(auth!.RefreshToken, stored);
        Assert.Equal(Sha256Hex(auth.RefreshToken), stored);
        Assert.Equal(stored, RefreshToken.Hash(auth.RefreshToken));
    }

    [Fact]
    public async Task StoredValueCannotBeUsedAsRefreshToken()
    {
        AppDbContext db = CreateDbContext();
        var sut = new AuthService(db, CreateConfiguration());
        _ = await sut.RegisterAsync(new RegisterRequest("a@b.com", "pass"));
        string stored = (await db.RefreshTokens.SingleAsync()).TokenHash;

        AuthResponse? result = await sut.RefreshAsync(stored);

        Assert.Null(result);
    }

    [Fact]
    public async Task OnlyOneOfManyParallelRefreshesWithSameTokenSucceeds()
    {
        string refreshToken;
        await using (AppDbContext setup = CreateDbContext())
        {
            AuthResponse? auth = await new AuthService(
                setup,
                CreateConfiguration()
            ).RegisterAsync(new RegisterRequest("a@b.com", "pass"));
            refreshToken = auth!.RefreshToken;
        }

        AuthResponse?[] results = await Task.WhenAll(
            Enumerable
                .Range(0, 10)
                .Select(async _ =>
                {
                    await using AppDbContext db = CreateDbContext();
                    return await new AuthService(db, CreateConfiguration()).RefreshAsync(
                        refreshToken
                    );
                })
        );

        _ = Assert.Single(results, r => r is not null);
        await using AppDbContext verify = CreateDbContext();
        Assert.Equal(
            1,
            await verify.RefreshTokens.CountAsync(rt => rt.RevokedAt == null)
        );
    }

    private async Task<AuthResponse> RegisterAsync()
    {
        await using AppDbContext db = CreateDbContext();
        AuthResponse? auth = await new AuthService(
            db,
            CreateConfiguration()
        ).RegisterAsync(new RegisterRequest("a@b.com", "pass"));
        return auth!;
    }

    private async Task<AuthResponse?> RefreshAsync(string token)
    {
        await using AppDbContext db = CreateDbContext();
        return await new AuthService(db, CreateConfiguration()).RefreshAsync(token);
    }

    private async Task<RefreshToken> StoredAsync(string token)
    {
        await using AppDbContext db = CreateDbContext();
        return await db.RefreshTokens.SingleAsync(rt => rt.TokenHash == Sha256Hex(token));
    }

    /// <summary>Makes the token look as if it had been used that long ago.</summary>
    private async Task SetUsedAsync(string token, TimeSpan ago)
    {
        await using AppDbContext db = CreateDbContext();
        DateTimeOffset revokedAt = DateTimeOffset.UtcNow - ago;
        _ = await db
            .RefreshTokens.Where(rt => rt.TokenHash == Sha256Hex(token))
            .ExecuteUpdateAsync(update =>
                update.SetProperty(rt => rt.RevokedAt, (DateTimeOffset?)revokedAt)
            );
    }

    [Fact]
    public async Task RefreshedTokenStaysInTheFamilyAndLoginStartsAnother()
    {
        AuthResponse registered = await RegisterAsync();
        AuthResponse? refreshed = await RefreshAsync(registered.RefreshToken);
        await using AppDbContext db = CreateDbContext();
        AuthResponse? login = await new AuthService(db, CreateConfiguration()).LoginAsync(
            new LoginRequest("a@b.com", "pass")
        );

        Guid family = (await StoredAsync(registered.RefreshToken)).FamilyId;

        Assert.NotEqual(Guid.Empty, family);
        Assert.Equal(family, (await StoredAsync(refreshed!.RefreshToken)).FamilyId);
        Assert.NotEqual(family, (await StoredAsync(login!.RefreshToken)).FamilyId);
    }

    [Fact]
    public async Task ReuseOfAnOldTokenRevokesItsFamilyOnly()
    {
        AuthResponse first = await RegisterAsync();
        AuthResponse? second = await RefreshAsync(first.RefreshToken);
        AuthResponse? third = await RefreshAsync(second!.RefreshToken);
        await using AppDbContext db = CreateDbContext();
        AuthResponse? otherDevice = await new AuthService(
            db,
            CreateConfiguration()
        ).LoginAsync(new LoginRequest("a@b.com", "pass"));
        await SetUsedAsync(
            first.RefreshToken,
            AuthService.ReuseGracePeriod + TimeSpan.FromSeconds(1)
        );

        AuthResponse? reused = await RefreshAsync(first.RefreshToken);

        Assert.Null(reused);
        Assert.Null(await RefreshAsync(third!.RefreshToken));
        Assert.NotNull(await RefreshAsync(otherDevice!.RefreshToken));
    }

    [Fact]
    public async Task ReuseOfAnExpiredTokenRevokesItsFamilyToo()
    {
        AuthResponse first = await RegisterAsync();
        AuthResponse? second = await RefreshAsync(first.RefreshToken);
        await using AppDbContext db = CreateDbContext();
        RefreshToken original = await db.RefreshTokens.SingleAsync(rt =>
            rt.TokenHash == Sha256Hex(first.RefreshToken)
        );
        _ = db.RefreshTokens.Remove(original);
        _ = await db.SaveChangesAsync();
        _ = db.RefreshTokens.Add(
            new RefreshToken(
                original.Id,
                original.TokenHash,
                original.UserId,
                original.FamilyId,
                original.CreatedAt,
                DateTimeOffset.UtcNow.AddDays(-1)
            )
        );
        _ = await db.SaveChangesAsync();
        await SetUsedAsync(first.RefreshToken, TimeSpan.FromDays(8));

        AuthResponse? reused = await RefreshAsync(first.RefreshToken);

        Assert.Null(reused);
        Assert.Null(await RefreshAsync(second!.RefreshToken));
    }

    [Fact]
    public async Task RepeatedRequestIsRejectedButDoesNotEndTheSession()
    {
        AuthResponse first = await RegisterAsync();
        AuthResponse? second = await RefreshAsync(first.RefreshToken);
        await SetUsedAsync(
            first.RefreshToken,
            AuthService.ReuseGracePeriod - TimeSpan.FromSeconds(10)
        );

        AuthResponse? repeated = await RefreshAsync(first.RefreshToken);

        Assert.Null(repeated);
        Assert.NotNull(await RefreshAsync(second!.RefreshToken));
    }

    [Fact]
    public async Task ReuseLeavesNoValidTokenWhenTheFamilyIsRefreshedAtTheSameTime()
    {
        AuthResponse first = await RegisterAsync();

        // Whichever request comes first, the family has to end up revoked.
        for (int i = 0; i < 20; i++)
        {
            await using AppDbContext db = CreateDbContext();
            AuthResponse? login = await new AuthService(
                db,
                CreateConfiguration()
            ).LoginAsync(new LoginRequest("a@b.com", "pass"));
            string old = login!.RefreshToken;
            AuthResponse? current = await RefreshAsync(old);
            await SetUsedAsync(old, TimeSpan.FromHours(1));

            _ = await Task.WhenAll(
                RefreshAsync(current!.RefreshToken),
                RefreshAsync(old)
            );

            Guid family = (await StoredAsync(old)).FamilyId;
            Assert.False(
                await db.RefreshTokens.AnyAsync(rt =>
                    rt.FamilyId == family && rt.RevokedAt == null
                )
            );
        }

        Assert.NotNull(await RefreshAsync(first.RefreshToken));
    }

    private static string UserIdOf(AuthResponse response)
    {
        return new JwtSecurityTokenHandler()
            .ReadJwtToken(response.AccessToken)
            .Claims.Single(c => c.Type == ClaimTypes.NameIdentifier)
            .Value;
    }
}
