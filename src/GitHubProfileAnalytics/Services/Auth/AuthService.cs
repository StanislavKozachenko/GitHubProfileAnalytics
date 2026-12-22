using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.DTOs.Auth;
using GitHubProfileAnalytics.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace GitHubProfileAnalytics.Services.Auth;

public class AuthService(AppDbContext context, IConfiguration configuration)
    : IAuthService
{
    /// <summary>
    /// How long after its use a refresh token may be presented again without being
    /// taken for stolen. It is rejected all the same. Covers clients that send the
    /// same token in parallel requests or repeat a request that seemed to fail.
    /// </summary>
    public static readonly TimeSpan ReuseGracePeriod = TimeSpan.FromSeconds(30);

    public async Task<AuthResponse?> RegisterAsync(RegisterRequest request)
    {
        string email = EmailNormalizer.Normalize(request.Email);

        // Accounts created before emails were normalized may be stored in mixed case.
        string pattern = EmailNormalizer.ToLikePattern(email);
        bool exists = await context.Users.AnyAsync(u =>
            EF.Functions.ILike(u.Email, pattern, EmailNormalizer.LikeEscape)
        );
        if (exists)
        {
            return null;
        }

        var user = new User(
            Guid.NewGuid(),
            email,
            BCrypt.Net.BCrypt.HashPassword(request.Password),
            DateTimeOffset.UtcNow
        );

        _ = context.Users.Add(user);
        try
        {
            _ = await context.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
            when (ex.InnerException
                    is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation }
            )
        {
            // The same email was registered by a concurrent request.
            context.Entry(user).State = EntityState.Detached;
            return null;
        }

        return await GenerateTokenPairAsync(user, Guid.NewGuid());
    }

    public async Task<AuthResponse?> LoginAsync(LoginRequest request)
    {
        string email = EmailNormalizer.Normalize(request.Email);

        // Usually a single row. Accounts created before emails were normalized may
        // differ only by case, so the password decides which one is meant.
        string pattern = EmailNormalizer.ToLikePattern(email);
        List<User> candidates = await context
            .Users.Where(u =>
                EF.Functions.ILike(u.Email, pattern, EmailNormalizer.LikeEscape)
            )
            .OrderBy(u => u.CreatedAt)
            .ToListAsync();
        User? user = candidates.FirstOrDefault(u =>
            BCrypt.Net.BCrypt.Verify(request.Password, u.PasswordHash)
        );

        return user is null ? null : await GenerateTokenPairAsync(user, Guid.NewGuid());
    }

    public async Task<AuthResponse?> RefreshAsync(string token)
    {
        string tokenHash = RefreshToken.Hash(token);

        await using IDbContextTransaction transaction =
            await context.Database.BeginTransactionAsync();

        // Refreshes of one user run one after another. Otherwise a token issued while
        // its family is being revoked would stay valid.
        List<User> users = await context
            .Users.FromSql(
                $"""
                SELECT u.*
                FROM "Users" AS u
                JOIN "RefreshTokens" AS t ON t."UserId" = u."Id"
                WHERE t."Token" = {tokenHash}
                FOR NO KEY UPDATE OF u
                """
            )
            .ToListAsync();
        if (users is not [User user])
        {
            return null;
        }

        // Read after the lock is taken, to see what the previous request did.
        RefreshToken refreshToken = await context
            .RefreshTokens.AsNoTracking()
            .SingleAsync(rt => rt.TokenHash == tokenHash);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (refreshToken.RevokedAt is DateTimeOffset revokedAt)
        {
            if (now - revokedAt > ReuseGracePeriod)
            {
                await RevokeAsync(
                    context.RefreshTokens.Where(rt =>
                        rt.FamilyId == refreshToken.FamilyId && rt.RevokedAt == null
                    ),
                    now
                );
                await transaction.CommitAsync();
            }

            return null;
        }

        if (refreshToken.ExpiresAt <= now)
        {
            return null;
        }

        await RevokeAsync(
            context.RefreshTokens.Where(rt => rt.Id == refreshToken.Id),
            now
        );
        AuthResponse response = await GenerateTokenPairAsync(user, refreshToken.FamilyId);
        await transaction.CommitAsync();

        return response;
    }

    private static async Task RevokeAsync(
        IQueryable<RefreshToken> tokens,
        DateTimeOffset now
    )
    {
        _ = await tokens.ExecuteUpdateAsync(update =>
            update.SetProperty(rt => rt.RevokedAt, (DateTimeOffset?)now)
        );
    }

    private async Task<AuthResponse> GenerateTokenPairAsync(User user, Guid familyId)
    {
        string issuer = configuration.GetRequired("Jwt:Issuer");
        string audience = configuration.GetRequired("Jwt:Audience");

        var key = new SymmetricSecurityKey(configuration.GetJwtSigningKey());
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        Claim[] claims =
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Email, user.Email),
        ];

        var jwtToken = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: credentials
        );

        string refreshTokenValue = Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(64)
        );
        var refreshToken = new RefreshToken(
            Guid.NewGuid(),
            RefreshToken.Hash(refreshTokenValue),
            user.Id,
            familyId,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow.AddDays(7)
        );

        _ = context.RefreshTokens.Add(refreshToken);
        _ = await context.SaveChangesAsync();

        return new AuthResponse(
            new JwtSecurityTokenHandler().WriteToken(jwtToken),
            refreshTokenValue
        );
    }
}
