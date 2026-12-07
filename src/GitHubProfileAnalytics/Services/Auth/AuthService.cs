using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.DTOs.Auth;
using GitHubProfileAnalytics.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace GitHubProfileAnalytics.Services.Auth;

public class AuthService(AppDbContext context, IConfiguration configuration)
    : IAuthService
{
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

        return await GenerateTokenPairAsync(user);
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

        return user is null ? null : await GenerateTokenPairAsync(user);
    }

    public async Task<AuthResponse?> RefreshAsync(string token)
    {
        string tokenHash = RefreshToken.Hash(token);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        RefreshToken? refreshToken = await context
            .RefreshTokens.AsNoTracking()
            .FirstOrDefaultAsync(rt => rt.TokenHash == tokenHash);

        if (
            refreshToken is null
            || refreshToken.RevokedAt is not null
            || refreshToken.ExpiresAt <= now
        )
        {
            return null;
        }

        User? user = await context.Users.FindAsync(refreshToken.UserId);
        if (user is null)
        {
            return null;
        }

        // Revoked with a conditional update, so that only one of several
        // concurrent requests presenting the same token gets a new pair.
        int revoked = await context
            .RefreshTokens.Where(rt => rt.Id == refreshToken.Id && rt.RevokedAt == null)
            .ExecuteUpdateAsync(update =>
                update.SetProperty(rt => rt.RevokedAt, (DateTimeOffset?)now)
            );

        return revoked == 0 ? null : await GenerateTokenPairAsync(user);
    }

    private async Task<AuthResponse> GenerateTokenPairAsync(User user)
    {
        string jwtKey = configuration.GetRequired("Jwt:Key");
        string issuer = configuration.GetRequired("Jwt:Issuer");
        string audience = configuration.GetRequired("Jwt:Audience");

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtKey));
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
