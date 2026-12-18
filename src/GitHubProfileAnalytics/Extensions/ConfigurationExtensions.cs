using System.Text;

namespace GitHubProfileAnalytics.Extensions;

public static class ConfigurationExtensions
{
    // HMAC-SHA256 needs a key of at least 256 bits.
    public const int MinJwtKeyBytes = 32;

    public const int DefaultGitHubTimeoutSeconds = 15;

    public static string GetRequired(this IConfiguration configuration, string key)
    {
        string? value = configuration[key];
        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"{key} is not configured")
            : value;
    }

    public static byte[] GetJwtSigningKey(this IConfiguration configuration)
    {
        byte[] key = Encoding.UTF8.GetBytes(configuration.GetRequired("Jwt:Key"));
        return key.Length < MinJwtKeyBytes
            ? throw new InvalidOperationException(
                $"Jwt:Key must be at least {MinJwtKeyBytes} bytes long to sign tokens "
                    + $"with HMAC-SHA256, but it is {key.Length} bytes long"
            )
            : key;
    }

    /// <summary>
    /// Throws when the settings needed to issue and validate tokens are missing or
    /// unusable. Called at startup so that a broken deployment fails immediately
    /// instead of on the first request.
    /// </summary>
    public static void ValidateJwtSettings(this IConfiguration configuration)
    {
        _ = configuration.GetJwtSigningKey();
        _ = configuration.GetRequired("Jwt:Issuer");
        _ = configuration.GetRequired("Jwt:Audience");
    }

    /// <summary>How long a single request to GitHub may take.</summary>
    public static TimeSpan GetGitHubTimeout(this IConfiguration configuration)
    {
        int seconds = configuration.GetValue(
            "GitHub:TimeoutSeconds",
            DefaultGitHubTimeoutSeconds
        );
        return seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : throw new InvalidOperationException(
                "GitHub:TimeoutSeconds must be greater than 0"
            );
    }

    /// <summary>
    /// Throws when a setting without which the application cannot serve requests is
    /// missing or unusable.
    /// </summary>
    public static void ValidateRequiredSettings(this IConfiguration configuration)
    {
        configuration.ValidateJwtSettings();
        _ = configuration.GetRequired("GitHub:Token");
        _ = configuration.GetGitHubTimeout();
        _ = configuration.GetRequired("ConnectionStrings:DefaultConnection");
        configuration.ValidateAuthRateLimit();
    }
}
