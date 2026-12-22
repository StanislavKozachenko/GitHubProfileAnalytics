using System.Security.Cryptography;
using System.Text;

namespace GitHubProfileAnalytics.Domain;

public class RefreshToken(
    Guid id,
    string tokenHash,
    Guid userId,
    Guid familyId,
    DateTimeOffset createdAt,
    DateTimeOffset expiresAt
)
{
    public Guid Id { get; init; } = id;

    /// <summary>
    /// SHA-256 of the token handed to the client. The token itself is never stored.
    /// </summary>
    public string TokenHash { get; init; } = tokenHash;
    public Guid UserId { get; init; } = userId;

    /// <summary>
    /// Shared by all tokens that descend from the same login or registration.
    /// </summary>
    public Guid FamilyId { get; init; } = familyId;
    public DateTimeOffset CreatedAt { get; init; } = createdAt;
    public DateTimeOffset ExpiresAt { get; init; } = expiresAt;
    public DateTimeOffset? RevokedAt { get; private set; }

    /// <summary>
    /// Lower-case hex SHA-256 of the UTF-8 bytes of the token. Must stay in sync
    /// with the SQL in the HashRefreshTokens migration.
    /// </summary>
    public static string Hash(string token)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }
}
