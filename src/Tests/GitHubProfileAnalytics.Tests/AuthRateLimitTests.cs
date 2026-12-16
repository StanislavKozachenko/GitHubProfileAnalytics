using System.Collections.Concurrent;
using System.Net;
using GitHubProfileAnalytics.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace GitHubProfileAnalytics.Tests;

public sealed class AuthRateLimitTests : IDisposable
{
    private const string Proxy = "172.18.0.2";

    private readonly WarningLog _log = new();
    private readonly WebApplicationFactory<Program> _original = new();

    public void Dispose()
    {
        _original.Dispose();
        _log.Dispose();
    }

    /// <summary>Allows two requests per hour unless the settings say otherwise.</summary>
    private WebApplicationFactory<Program> CreateFactory(
        params (string Key, string Value)[] settings
    )
    {
        Dictionary<string, string?> configuration = new()
        {
            ["Jwt:Key"] = "0123456789abcdef0123456789abcdef",
            ["Jwt:Issuer"] = "test-issuer",
            ["Jwt:Audience"] = "test-audience",
            ["GitHub:Token"] = "test-token",
            ["ConnectionStrings:DefaultConnection"] = "Host=unused",
            ["AuthRateLimit:PermitLimit"] = "2",
            ["AuthRateLimit:WindowSeconds"] = "3600",
        };
        foreach ((string key, string value) in settings)
        {
            configuration[key] = value;
        }

        // Disposed together with the original factory.
        return _original.WithWebHostBuilder(builder =>
        {
            _ = builder.ConfigureAppConfiguration(
                (_, config) => config.AddInMemoryCollection(configuration)
            );
            _ = builder.ConfigureLogging(logging => logging.AddProvider(_log));
        });
    }

    // The body is invalid, so a request that is let through is answered with 400
    // without touching the database.
    private static async Task<HttpResponse> SendAsync(
        WebApplicationFactory<Program> factory,
        string address,
        string? forwardedFor = null,
        string endpoint = "register"
    )
    {
        HttpContext context = await factory.Server.SendAsync(c =>
        {
            c.Connection.RemoteIpAddress = IPAddress.Parse(address);
            c.Request.Method = HttpMethods.Post;
            c.Request.Scheme = "https";
            c.Request.Path = $"/api/auth/{endpoint}";
            c.Request.ContentType = "application/json";
            c.Request.Body = new MemoryStream("[]"u8.ToArray());
            if (forwardedFor is not null)
            {
                c.Request.Headers["X-Forwarded-For"] = forwardedFor;
            }
        });
        return context.Response;
    }

    private static async Task<int[]> SendManyAsync(
        WebApplicationFactory<Program> factory,
        params (string Address, string? ForwardedFor)[] requests
    )
    {
        List<int> statuses = [];
        foreach ((string address, string? forwardedFor) in requests)
        {
            statuses.Add((await SendAsync(factory, address, forwardedFor)).StatusCode);
        }

        return [.. statuses];
    }

    [Fact]
    public async Task RequestsAboveTheLimitReturn429WithRetryAfter()
    {
        using WebApplicationFactory<Program> factory = CreateFactory();

        // All endpoints count towards the same limit.
        HttpResponse first = await SendAsync(factory, "203.0.113.1", null, "register");
        HttpResponse second = await SendAsync(factory, "203.0.113.1", null, "login");
        HttpResponse third = await SendAsync(factory, "203.0.113.1", null, "refresh");

        Assert.Equal(StatusCodes.Status400BadRequest, first.StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, second.StatusCode);
        Assert.Equal(StatusCodes.Status429TooManyRequests, third.StatusCode);
        Assert.InRange(int.Parse(third.Headers.RetryAfter.ToString()), 1, 3600);
        Assert.StartsWith("application/problem+json", third.ContentType);
    }

    [Fact]
    public async Task EachClientHasItsOwnLimit()
    {
        using WebApplicationFactory<Program> factory = CreateFactory();

        int[] statuses = await SendManyAsync(
            factory,
            ("203.0.113.1", null),
            ("203.0.113.1", null),
            ("203.0.113.1", null),
            ("203.0.113.2", null)
        );

        Assert.Equal([400, 400, 429, 400], statuses);
    }

    [Fact]
    public async Task OtherEndpointsAreNotLimited()
    {
        using WebApplicationFactory<Program> factory = CreateFactory();
        HttpClient client = factory.CreateClient();

        for (int i = 0; i < 5; i++)
        {
            HttpResponseMessage response = await client.GetAsync("/api/github/octocat");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task ForwardedAddressFromAnUnknownSenderIsIgnored()
    {
        using WebApplicationFactory<Program> factory = CreateFactory();

        int[] statuses = await SendManyAsync(
            factory,
            ("203.0.113.1", "198.51.100.1"),
            ("203.0.113.1", "198.51.100.2"),
            ("203.0.113.1", "198.51.100.3"),
            ("203.0.113.1", "198.51.100.4")
        );

        Assert.Equal([400, 400, 429, 429], statuses);
        // An unlisted proxy looks the same, so the administrator is told, once.
        Assert.Contains("ReverseProxy:KnownProxies", Assert.Single(_log.Messages));
    }

    [Theory]
    [InlineData(Proxy, Proxy)]
    [InlineData("172.18.0.0/16", Proxy)]
    [InlineData("172.18.0.0/16", "::ffff:172.18.0.2")]
    [InlineData("10.0.0.1", "127.0.0.1")]
    public async Task ClientsOfAKnownProxyHaveTheirOwnLimits(string known, string sender)
    {
        using WebApplicationFactory<Program> factory = CreateFactory(
            ("ReverseProxy:KnownProxies:0", known)
        );

        // The first address is what the client itself sent. It must not count.
        int[] statuses = await SendManyAsync(
            factory,
            (sender, "192.0.2.1, 198.51.100.1"),
            (sender, "192.0.2.2, 198.51.100.1"),
            (sender, "192.0.2.3, 198.51.100.1"),
            (sender, "198.51.100.2")
        );

        Assert.Equal([400, 400, 429, 400], statuses);
        Assert.Empty(_log.Messages);
    }

    [Fact]
    public async Task ChainOfKnownProxiesIsFollowedToTheClient()
    {
        using WebApplicationFactory<Program> factory = CreateFactory(
            ("ReverseProxy:KnownProxies:0", "172.18.0.0/16"),
            ("ReverseProxy:KnownProxies:1", "10.0.0.1")
        );

        int[] statuses = await SendManyAsync(
            factory,
            (Proxy, "198.51.100.1, 10.0.0.1"),
            (Proxy, "198.51.100.1, 10.0.0.1"),
            (Proxy, "198.51.100.1, 10.0.0.1"),
            (Proxy, "198.51.100.2, 10.0.0.1")
        );

        Assert.Equal([400, 400, 429, 400], statuses);
    }

    // The host adds the forwarded headers middleware itself in this mode and trusts
    // the last address from any sender.
    [Fact]
    public async Task ForwardedHeadersEnabledByTheHostAreAppliedOnce()
    {
        using WebApplicationFactory<Program> factory = CreateFactory()
            .WithWebHostBuilder(builder =>
                builder.UseSetting("FORWARDEDHEADERS_ENABLED", "true")
            );

        int[] statuses = await SendManyAsync(
            factory,
            (Proxy, "192.0.2.1, 198.51.100.1"),
            (Proxy, "192.0.2.2, 198.51.100.1"),
            (Proxy, "192.0.2.3, 198.51.100.1"),
            (Proxy, "198.51.100.2")
        );

        Assert.Equal([400, 400, 429, 400], statuses);
    }

    [Fact]
    public async Task LimitOfZeroTurnsTheLimitOff()
    {
        using WebApplicationFactory<Program> factory = CreateFactory(
            ("AuthRateLimit:PermitLimit", "0")
        );

        for (int i = 0; i < AuthRateLimiting.DefaultPermitLimit + 5; i++)
        {
            HttpResponse response = await SendAsync(factory, "203.0.113.1");
            Assert.Equal(StatusCodes.Status400BadRequest, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("AuthRateLimit:PermitLimit", "-1")]
    [InlineData("AuthRateLimit:WindowSeconds", "0")]
    [InlineData("ReverseProxy:KnownProxies:0", "proxy.local")]
    public void StartupFailsWhenASettingIsUnusable(string key, string value)
    {
        using WebApplicationFactory<Program> factory = CreateFactory((key, value));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            factory.CreateClient
        );

        Assert.Contains(key.TrimEnd('0', ':'), ex.Message);
    }

    [Theory]
    [InlineData("203.0.113.1", "203.0.113.1")]
    [InlineData("::ffff:203.0.113.1", "203.0.113.1")]
    [InlineData("2001:db8:1:2:3:4:5:6", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void ClientKeyIsTheAddressOrTheIPv6Network(string address, string expected)
    {
        Assert.Equal(expected, AuthRateLimiting.GetClientKey(IPAddress.Parse(address)));
    }

    [Fact]
    public void ClientsWithoutAddressShareAKey()
    {
        Assert.Equal("unknown", AuthRateLimiting.GetClientKey(null));
    }

    /// <summary>Collects the warnings logged by the rate limiting.</summary>
    private sealed class WarningLog : ILoggerProvider, ILogger
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IReadOnlyCollection<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName)
        {
            return categoryName == typeof(AuthRateLimiting).FullName
                ? this
                : Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= LogLevel.Warning;
        }

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            _messages.Enqueue(formatter(state, exception));
        }

        public void Dispose() { }
    }
}
