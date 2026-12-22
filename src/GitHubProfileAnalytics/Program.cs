using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Exceptions;
using GitHubProfileAnalytics.Extensions;
using GitHubProfileAnalytics.Services.Analytics;
using GitHubProfileAnalytics.Services.Auth;
using GitHubProfileAnalytics.Services.GitHub;
using GitHubProfileAnalytics.Services.Maintenance;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Octokit;
using Scalar.AspNetCore;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection"))
);
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IAuthService, AuthService>();

builder
    .Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration.GetRequired("Jwt:Issuer"),
            ValidAudience = builder.Configuration.GetRequired("Jwt:Audience"),
            IssuerSigningKey = new SymmetricSecurityKey(
                builder.Configuration.GetJwtSigningKey()
            ),
        }
    );

builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<IGitHubClient>(sp =>
    GitHubClientFactory.Create(
        sp.GetRequiredService<IConfiguration>(),
        sp.GetRequiredService<IHttpContextAccessor>()
    )
);

builder.Services.AddScoped<IGitHubService, GitHubService>();
builder.Services.AddScoped<IProfileCacheService, ProfileCacheService>();
builder.Services.AddScoped<IAnalyticsService, AnalyticsService>();
builder.Services.AddScoped<IAnalyticsCacheService, AnalyticsCacheService>();
builder.Services.AddScoped<IComparisonService, ComparisonService>();
builder.Services.AddScoped<ISearchHistoryService, SearchHistoryService>();

builder.Services.AddHostedService<ExpiredDataCleanup>();

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

builder.Services.AddAuthRateLimiting();

builder.Services.AddControllers();
builder.Services.AddOpenApi();

WebApplication app = builder.Build();

app.Configuration.ValidateRequiredSettings();

app.UseClientAddress();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    _ = app.MapOpenApi();
    _ = app.MapScalarApiReference();
}
else
{
    _ = app.UseHsts();
}

app.UseHttpsRedirection();

app.UseRouting();

app.UseRateLimiter();

app.UseAuthentication();

app.UseAuthorization();

app.MapControllers();

app.Run();
