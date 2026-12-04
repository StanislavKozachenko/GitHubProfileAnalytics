using System.ComponentModel.DataAnnotations;
using System.Text;
using GitHubProfileAnalytics.Services.Auth;

namespace GitHubProfileAnalytics.DTOs.Auth;

public class RegisterRequest(string email, string password) : IValidatableObject
{
    public const string MinPasswordLengthKey = "Auth:MinPasswordLength";
    public const int DefaultMinPasswordLength = 1;

    // BCrypt ignores everything after the first 72 bytes of a password.
    public const int MaxPasswordBytes = 72;

    public string Email { get; init; } = email;
    public string Password { get; init; } = password;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!EmailNormalizer.IsValid(Email))
        {
            yield return new ValidationResult(
                "Email must be a valid email address.",
                [nameof(Email)]
            );
        }

        if (string.IsNullOrWhiteSpace(Password))
        {
            yield return new ValidationResult(
                "Password must not be empty.",
                [nameof(Password)]
            );
            yield break;
        }

        int minLength = validationContext
            .GetService<IConfiguration>()
            ?.GetValue(MinPasswordLengthKey, DefaultMinPasswordLength)
            ?? DefaultMinPasswordLength;
        if (Password.Length < minLength)
        {
            yield return new ValidationResult(
                $"Password must be at least {minLength} characters long.",
                [nameof(Password)]
            );
        }

        if (Encoding.UTF8.GetByteCount(Password) > MaxPasswordBytes)
        {
            yield return new ValidationResult(
                $"Password must not be longer than {MaxPasswordBytes} bytes.",
                [nameof(Password)]
            );
        }
    }
}
