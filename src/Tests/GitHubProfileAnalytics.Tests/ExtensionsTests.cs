using GitHubProfileAnalytics.Extensions;
using Microsoft.Extensions.Configuration;

namespace GitHubProfileAnalytics.Tests;

public class ExtensionsTests
{
    private static IConfiguration BuildConfig(Dictionary<string, string?> values)
    {
        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [Fact]
    public void GetRequiredReturnsValueWhenKeyExists()
    {
        IConfiguration config = BuildConfig(
            new Dictionary<string, string?> { ["MyKey"] = "myvalue" }
        );

        string result = config.GetRequired("MyKey");

        Assert.Equal("myvalue", result);
    }

    [Fact]
    public void GetRequiredThrowsWhenKeyMissing()
    {
        IConfiguration config = BuildConfig([]);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            config.GetRequired("Missing:Key")
        );

        Assert.Contains("Missing:Key", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void GetRequiredThrowsWhenValueIsBlank(string value)
    {
        IConfiguration config = BuildConfig(
            new Dictionary<string, string?> { ["Blank:Key"] = value }
        );

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            config.GetRequired("Blank:Key")
        );

        Assert.Equal("Blank:Key is not configured", ex.Message);
    }

    private static Dictionary<string, string?> JwtSettings(
        string? key = "0123456789abcdef0123456789abcdef",
        string? issuer = "issuer",
        string? audience = "audience"
    )
    {
        return new()
        {
            ["Jwt:Key"] = key,
            ["Jwt:Issuer"] = issuer,
            ["Jwt:Audience"] = audience,
        };
    }

    [Fact]
    public void GetJwtSigningKeyReturnsUtf8BytesOfKey()
    {
        IConfiguration config = BuildConfig(JwtSettings());

        byte[] key = config.GetJwtSigningKey();

        Assert.Equal("0123456789abcdef0123456789abcdef"u8.ToArray(), key);
        Assert.Equal(32, key.Length);
    }

    [Fact]
    public void GetJwtSigningKeyThrowsWhenKeyIsOneByteTooShort()
    {
        IConfiguration config = BuildConfig(
            JwtSettings(key: "0123456789abcdef0123456789abcde")
        );

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            config.GetJwtSigningKey
        );

        Assert.Contains("Jwt:Key must be at least 32 bytes", ex.Message);
        Assert.Contains("it is 31 bytes", ex.Message);
    }

    [Fact]
    public void GetJwtSigningKeyCountsBytesNotCharacters()
    {
        // 16 two-byte characters are 32 bytes
        IConfiguration config = BuildConfig(JwtSettings(key: new string('é', 16)));

        Assert.Equal(32, config.GetJwtSigningKey().Length);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void GetJwtSigningKeyThrowsWhenKeyIsNotConfigured(string? key)
    {
        IConfiguration config = BuildConfig(JwtSettings(key: key));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            config.GetJwtSigningKey
        );

        Assert.Equal("Jwt:Key is not configured", ex.Message);
    }

    [Fact]
    public void ValidateJwtSettingsAcceptsCompleteSettings()
    {
        BuildConfig(JwtSettings()).ValidateJwtSettings();
    }

    [Fact]
    public void ValidateJwtSettingsThrowsWhenKeyIsTooShort()
    {
        IConfiguration config = BuildConfig(JwtSettings(key: "short"));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            config.ValidateJwtSettings
        );

        Assert.Contains("Jwt:Key", ex.Message);
    }

    [Fact]
    public void ValidateJwtSettingsThrowsWhenIssuerIsMissing()
    {
        IConfiguration config = BuildConfig(JwtSettings(issuer: ""));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            config.ValidateJwtSettings
        );

        Assert.Equal("Jwt:Issuer is not configured", ex.Message);
    }

    [Fact]
    public void ValidateJwtSettingsThrowsWhenAudienceIsMissing()
    {
        IConfiguration config = BuildConfig(JwtSettings(audience: null));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            config.ValidateJwtSettings
        );

        Assert.Equal("Jwt:Audience is not configured", ex.Message);
    }

    [Fact]
    public void GetThresholdReturnsOffsetBasedOnConfiguredTtl()
    {
        IConfiguration config = BuildConfig(
            new Dictionary<string, string?> { ["Cache:TtlHours"] = "2" }
        );
        DateTimeOffset before = DateTimeOffset.UtcNow.AddHours(-2);

        DateTimeOffset threshold = CacheHelper.GetThreshold(config, "Cache:TtlHours");

        DateTimeOffset after = DateTimeOffset.UtcNow.AddHours(-2);
        Assert.InRange(threshold, before, after);
    }

    [Fact]
    public void GetThresholdUsesDefaultWhenKeyMissing()
    {
        IConfiguration config = BuildConfig([]);
        DateTimeOffset before = DateTimeOffset.UtcNow.AddHours(-1);

        DateTimeOffset threshold = CacheHelper.GetThreshold(config, "Missing:Key");

        DateTimeOffset after = DateTimeOffset.UtcNow.AddHours(-1);
        Assert.InRange(threshold, before, after);
    }
}
