using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WindowsScriptRunner.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddPatchBaselines : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PatchBaselines",
            schema: "wsr",
            columns: table => new
            {
                Build = table.Column<int>(type: "int", nullable: false),
                Revision = table.Column<int>(type: "int", nullable: false),
                ReleaseDate = table.Column<DateOnly>(type: "date", nullable: false),
                UpdatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PatchBaselines", x => x.Build);
                table.CheckConstraint("CK_PatchBaselines_Numbers", "[Build] > 0 AND [Revision] >= 0");
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PatchBaselines",
            schema: "wsr");
    }
}
