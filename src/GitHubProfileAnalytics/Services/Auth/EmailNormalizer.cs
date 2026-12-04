namespace GitHubProfileAnalytics.Services.Auth;

public static class EmailNormalizer
{
    public const int MaxLength = 254;
    public const string LikeEscape = "\\";

    public static string Normalize(string email)
    {
        return email.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Escapes LIKE wildcards so that the email is matched literally by ILIKE.
    /// </summary>
    public static string ToLikePattern(string email)
    {
        return email
            .Replace(LikeEscape, LikeEscape + LikeEscape, StringComparison.Ordinal)
            .Replace("%", LikeEscape + "%", StringComparison.Ordinal)
            .Replace("_", LikeEscape + "_", StringComparison.Ordinal);
    }

    public static bool IsValid(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        string value = email.Trim();
        if (
            value.Length > MaxLength
            || value.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
        )
        {
            return false;
        }

        int at = value.IndexOf('@');
        return at > 0 && at == value.LastIndexOf('@') && at < value.Length - 1;
    }
}
