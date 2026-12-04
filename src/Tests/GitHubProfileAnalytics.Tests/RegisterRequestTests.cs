using System.ComponentModel.DataAnnotations;
using GitHubProfileAnalytics.DTOs.Auth;
using GitHubProfileAnalytics.Services.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GitHubProfileAnalytics.Tests;

public sealed class RegisterRequestTests
{
    private static List<ValidationResult> Validate(
        RegisterRequest request,
        int? minPasswordLength = null
    )
    {
        var services = new ServiceCollection();
        if (minPasswordLength is int min)
        {
            _ = services.AddSingleton<IConfiguration>(
                new ConfigurationBuilder()
                    .AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            [RegisterRequest.MinPasswordLengthKey] = min.ToString(),
                        }
                    )
                    .Build()
            );
        }

        return
        [
            .. request.Validate(
                new ValidationContext(request, services.BuildServiceProvider(), null)
            ),
        ];
    }

    [Theory]
    [InlineData("user@test.com")]
    [InlineData(" User@Test.com ")]
    [InlineData("first.last+tag@sub.example.org")]
    [InlineData("user_name@test.com")]
    public void AcceptsValidEmail(string email)
    {
        Assert.Empty(Validate(new RegisterRequest(email, "password")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("plain")]
    [InlineData("@test.com")]
    [InlineData("user@")]
    [InlineData("user@test@test.com")]
    [InlineData("us er@test.com")]
    [InlineData("user@te\tst.com")]
    public void RejectsInvalidEmail(string email)
    {
        ValidationResult error = Assert.Single(
            Validate(new RegisterRequest(email, "password"))
        );

        Assert.Equal([nameof(RegisterRequest.Email)], error.MemberNames);
        Assert.Contains("valid email", error.ErrorMessage);
    }

    [Fact]
    public void RejectsEmailLongerThanMaxLength()
    {
        string local = new('a', EmailNormalizer.MaxLength - "@test.com".Length);

        Assert.Empty(Validate(new RegisterRequest(local + "@test.com", "password")));
        _ = Assert.Single(
            Validate(new RegisterRequest(local + "a@test.com", "password"))
        );
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t\n")]
    public void RejectsBlankPassword(string password)
    {
        ValidationResult error = Assert.Single(
            Validate(new RegisterRequest("user@test.com", password))
        );

        Assert.Equal([nameof(RegisterRequest.Password)], error.MemberNames);
        Assert.Contains("empty", error.ErrorMessage);
    }

    [Fact]
    public void AcceptsAnyNonBlankPasswordByDefault()
    {
        Assert.Empty(Validate(new RegisterRequest("user@test.com", "p")));
    }

    [Fact]
    public void AppliesConfiguredMinimumPasswordLength()
    {
        ValidationResult error = Assert.Single(
            Validate(new RegisterRequest("user@test.com", "1234567"), 8)
        );

        Assert.Equal([nameof(RegisterRequest.Password)], error.MemberNames);
        Assert.Contains("at least 8", error.ErrorMessage);
        Assert.Empty(Validate(new RegisterRequest("user@test.com", "12345678"), 8));
    }

    [Fact]
    public void RejectsPasswordLongerThanBcryptLimitInBytes()
    {
        Assert.Empty(Validate(new RegisterRequest("user@test.com", new string('a', 72))));
        _ = Assert.Single(
            Validate(new RegisterRequest("user@test.com", new string('a', 73)))
        );
        // 37 two-byte characters are 74 bytes
        _ = Assert.Single(
            Validate(new RegisterRequest("user@test.com", new string('é', 37)))
        );
    }

    [Fact]
    public void ReportsEmailAndPasswordErrorsTogether()
    {
        Assert.Equal(2, Validate(new RegisterRequest("plain", "")).Count);
    }

    [Theory]
    [InlineData(" User@Test.COM ", "user@test.com")]
    [InlineData("user@test.com", "user@test.com")]
    public void NormalizeTrimsAndLowerCases(string email, string expected)
    {
        Assert.Equal(expected, EmailNormalizer.Normalize(email));
    }

    [Theory]
    [InlineData("user@test.com", "user@test.com")]
    [InlineData("a_b%c@test.com", @"a\_b\%c@test.com")]
    [InlineData(@"a\b@test.com", @"a\\b@test.com")]
    public void ToLikePatternEscapesWildcards(string email, string expected)
    {
        Assert.Equal(expected, EmailNormalizer.ToLikePattern(email));
    }
}
