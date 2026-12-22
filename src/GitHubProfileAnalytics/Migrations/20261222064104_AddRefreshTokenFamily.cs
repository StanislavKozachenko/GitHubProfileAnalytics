using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GitHubProfileAnalytics.Migrations;

/// <inheritdoc />
public partial class AddRefreshTokenFamily : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Which login an existing token descends from is not known. The default is
        // evaluated for every row, so each of them becomes a family of its own and
        // keeps working.
        _ = migrationBuilder.AddColumn<Guid>(
            name: "FamilyId",
            table: "RefreshTokens",
            type: "uuid",
            nullable: false,
            defaultValueSql: "gen_random_uuid()"
        );

        _ = migrationBuilder.CreateIndex(
            name: "IX_RefreshTokens_FamilyId",
            table: "RefreshTokens",
            column: "FamilyId"
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        _ = migrationBuilder.DropIndex(
            name: "IX_RefreshTokens_FamilyId",
            table: "RefreshTokens"
        );

        _ = migrationBuilder.DropColumn(name: "FamilyId", table: "RefreshTokens");
    }
}
