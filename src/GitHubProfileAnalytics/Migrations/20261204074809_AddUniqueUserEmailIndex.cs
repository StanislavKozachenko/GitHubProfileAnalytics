using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GitHubProfileAnalytics.Migrations;

/// <inheritdoc />
public partial class AddUniqueUserEmailIndex : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        _ = migrationBuilder.CreateIndex(
            name: "IX_Users_Email",
            table: "Users",
            column: "Email",
            unique: true
        );
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        _ = migrationBuilder.DropIndex(name: "IX_Users_Email", table: "Users");
    }
}
