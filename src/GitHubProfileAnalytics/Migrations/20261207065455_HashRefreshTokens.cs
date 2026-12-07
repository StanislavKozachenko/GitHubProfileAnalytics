using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GitHubProfileAnalytics.Migrations;

/// <inheritdoc />
public partial class HashRefreshTokens : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Replace every stored token with its SHA-256 (lower-case hex of the UTF-8
        // bytes, same as RefreshToken.Hash), so tokens already handed out keep
        // working until they expire.
        _ = migrationBuilder.Sql(
            """
            UPDATE "RefreshTokens"
            SET "Token" = encode(sha256(convert_to("Token", 'UTF8')), 'hex');
            """
        );

        _ = migrationBuilder.CreateIndex(
            name: "IX_RefreshTokens_Token",
            table: "RefreshTokens",
            column: "Token",
            unique: true
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        _ = migrationBuilder.DropIndex(
            name: "IX_RefreshTokens_Token",
            table: "RefreshTokens"
        );

        // Hashes cannot be turned back into tokens, and the previous version
        // would accept a stored hash as a token. All sessions have to log in again.
        _ = migrationBuilder.Sql("""DELETE FROM "RefreshTokens";""");
    }
}
