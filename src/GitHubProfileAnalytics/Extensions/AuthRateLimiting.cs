using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;

namespace GitHubProfileAnalytics.Extensions;

/// <summary>
/// Limits how often one client may call the authentication endpoints.
/// </summary>
public static partial class AuthRateLimiting
{
    public const string PolicyName = "auth";
    public const int DefaultPermitLimit = 20;
    public const int DefaultWindowSeconds = 60;

    public static void AddAuthRateLimiting(this IServiceCollection services)
    {
        // Configured through the container, so that the settings are read when the
        // host is complete.
        _ = services
            .AddOptions<ForwardedHeadersOptions>()
            .Configure<IConfiguration>(ConfigureForwardedHeaders);

        _ = services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            int warned = 0;
            options.OnRejected = (context, _) =>
            {
                SetRetryAfter(context);
                if (
                    IsFromUnknownProxy(context.HttpContext)
                    && Interlocked.Exchange(ref warned, 1) == 0
                )
                {
                    LogUnknownProxy(
                        context
                            .HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                            .CreateLogger(typeof(AuthRateLimiting).FullName!),
                        context.HttpContext.Connection.RemoteIpAddress
                    );
                }

                return ValueTask.CompletedTask;
            };
            _ = options.AddPolicy(PolicyName, CreatePartition);
        });
    }

    /// <summary>
    /// Replaces the address of a known reverse proxy with the one of its client.
    /// </summary>
    public static void UseClientAddress(this WebApplication app)
    {
        // With ASPNETCORE_FORWARDEDHEADERS_ENABLED the host has already added the
        // middleware. A second one would go on to the next address in the header,
        // which the client can choose freely.
        if (!app.Configuration.GetValue("FORWARDEDHEADERS_ENABLED", false))
        {
            _ = app.UseForwardedHeaders();
        }
    }

    /// <summary>
    /// Throws when the settings are unusable. Called at startup.
    /// </summary>
    public static void ValidateAuthRateLimit(this IConfiguration configuration)
    {
        _ = configuration.GetAuthRateLimit();
        ConfigureForwardedHeaders(new ForwardedHeadersOptions(), configuration);
    }

    /// <summary>
    /// The key requests of one client are counted under. An IPv6 client usually owns
    /// a whole /64 network, so its addresses share a key.
    /// </summary>
    public static string GetClientKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        byte[] bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    private static (int PermitLimit, TimeSpan Window) GetAuthRateLimit(
        this IConfiguration configuration
    )
    {
        int permitLimit = configuration.GetValue(
            "AuthRateLimit:PermitLimit",
            DefaultPermitLimit
        );
        int windowSeconds = configuration.GetValue(
            "AuthRateLimit:WindowSeconds",
            DefaultWindowSeconds
        );

        return permitLimit < 0
                ? throw new InvalidOperationException(
                    "AuthRateLimit:PermitLimit must not be negative"
                )
            : windowSeconds <= 0
                ? throw new InvalidOperationException(
                    "AuthRateLimit:WindowSeconds must be greater than 0"
                )
            : (permitLimit, TimeSpan.FromSeconds(windowSeconds));
    }

    /// <summary>
    /// The client address is taken from X-Forwarded-For only when the request comes
    /// from a proxy that is configured or runs on the same machine. From anyone else
    /// the header is ignored: a client could otherwise choose its own address.
    /// </summary>
    private static void ConfigureForwardedHeaders(
        ForwardedHeadersOptions options,
        IConfiguration configuration
    )
    {
        options.ForwardedHeaders |= ForwardedHeaders.XForwardedFor;

        string[] proxies = configuration
            .GetSection("ReverseProxy:KnownProxies")
            .Get<string[]>()
            ?? [];
        if (proxies.Length > 0)
        {
            // Every hop has to be a known proxy, so a chain of them can be followed.
            options.ForwardLimit = null;
        }

        foreach (string proxy in proxies)
        {
            if (IPAddress.TryParse(proxy, out IPAddress? address))
            {
                options.KnownProxies.Add(address);
            }
            else if (
                System.Net.IPNetwork.TryParse(proxy, out System.Net.IPNetwork network)
            )
            {
                options.KnownIPNetworks.Add(network);
            }
            else
            {
                throw new InvalidOperationException(
                    $"ReverseProxy:KnownProxies contains '{proxy}', which is neither "
                        + "an IP address nor a network such as 10.0.0.0/8"
                );
            }
        }
    }

    private static RateLimitPartition<string> CreatePartition(HttpContext context)
    {
        string client = GetClientKey(context.Connection.RemoteIpAddress);
        (int permitLimit, TimeSpan window) = context
            .RequestServices.GetRequiredService<IConfiguration>()
            .GetAuthRateLimit();

        return permitLimit == 0
            ? RateLimitPartition.GetNoLimiter(client)
            : RateLimitPartition.GetFixedWindowLimiter(
                client,
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permitLimit,
                    Window = window,
                    QueueLimit = 0,
                }
            );
    }

    private static void SetRetryAfter(OnRejectedContext context)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan delay))
        {
            context.HttpContext.Response.Headers[HeaderNames.RetryAfter] = (
                (long)Math.Ceiling(delay.TotalSeconds)
            ).ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Whether the request names a client that was not taken into account. The
    /// middleware adds X-Original-For when it accepts the header of a proxy.
    /// </summary>
    private static bool IsFromUnknownProxy(HttpContext context)
    {
        return context.Request.Headers.ContainsKey("X-Forwarded-For")
            && !context.Request.Headers.ContainsKey("X-Original-For");
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Rejected a request from {Address} that has an X-Forwarded-For header. "
            + "If this is the address of a reverse proxy, add it to "
            + "ReverseProxy:KnownProxies, otherwise its clients share one rate limit. "
            + "This is logged only once."
    )]
    private static partial void LogUnknownProxy(ILogger logger, IPAddress? address);
}
