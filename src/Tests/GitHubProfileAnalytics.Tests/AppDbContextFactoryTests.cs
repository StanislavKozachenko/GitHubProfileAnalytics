using GitHubProfileAnalytics.Data;
using Microsoft.EntityFrameworkCore;

namespace GitHubProfileAnalytics.Tests;

public sealed class AppDbContextFactoryTests : IDisposable
{
    private const string Variable = "ConnectionStrings__DefaultConnection";

    private readonly string? _original = Environment.GetEnvironmentVariable(Variable);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(Variable, _original);
    }

    [Fact]
    public void ConnectionStringIsReadFromEnvironmentVariable()
    {
        const string ConnectionString = "Host=from-environment;Database=analytics";
        Environment.SetEnvironmentVariable(Variable, ConnectionString);

        using AppDbContext context = new AppDbContextFactory().CreateDbContext([]);

        Assert.Equal(ConnectionString, context.Database.GetConnectionString());
    }
}
