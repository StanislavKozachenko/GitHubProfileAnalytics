using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GitHubProfileAnalytics.Migrations;

/// <inheritdoc />
public partial class AddCacheAndHistoryIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        DeleteDuplicates(migrationBuilder, "ProfileCaches");
        DeleteDuplicates(migrationBuilder, "AnalyticsCaches");

        _ = migrationBuilder.CreateIndex(
            name: "IX_ProfileCaches_GitHubUserName",
            table: "ProfileCaches",
            column: "GitHubUserName",
            unique: true
        );

        _ = migrationBuilder.CreateIndex(
            name: "IX_AnalyticsCaches_GitHubUserName",
            table: "AnalyticsCaches",
            column: "GitHubUserName",
            unique: true
        );

        _ = migrationBuilder.CreateIndex(
            name: "IX_SearchHistories_UserId_SearchedAt",
            table: "SearchHistories",
            columns: ["UserId", "SearchedAt"]
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        _ = migrationBuilder.DropIndex(
            name: "IX_SearchHistories_UserId_SearchedAt",
            table: "SearchHistories"
        );

        _ = migrationBuilder.DropIndex(
            name: "IX_AnalyticsCaches_GitHubUserName",
            table: "AnalyticsCaches"
        );

        _ = migrationBuilder.DropIndex(
            name: "IX_ProfileCaches_GitHubUserName",
            table: "ProfileCaches"
        );
    }

    /// <summary>
    /// Concurrent refreshes could store an entry twice. Keeps the newest row of each
    /// username. The lock stops an instance that is still running from adding another
    /// duplicate before the unique index exists; reading stays possible until then.
    /// </summary>
    private static void DeleteDuplicates(MigrationBuilder migrationBuilder, string table)
    {
        _ = migrationBuilder.Sql(
            $"""
            LOCK TABLE "{table}" IN SHARE ROW EXCLUSIVE MODE;

            DELETE FROM "{table}" AS old
            USING "{table}" AS newer
            WHERE old."GitHubUserName" = newer."GitHubUserName"
              AND (old."CachedAt", old."Id") < (newer."CachedAt", newer."Id");
            """
        );
    }
}
