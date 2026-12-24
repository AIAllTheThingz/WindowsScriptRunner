using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WindowsScriptRunner.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddServerCollections : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "LastCollectionJobId",
            schema: "wsr",
            table: "Servers",
            type: "uniqueidentifier",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ServerCollections",
            schema: "wsr",
            columns: table => new
            {
                JobId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                RunId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Failure = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                CollectedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                OsName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                OsEdition = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                Build = table.Column<int>(type: "int", nullable: true),
                Revision = table.Column<int>(type: "int", nullable: true),
                LastUpdateDate = table.Column<DateOnly>(type: "date", nullable: true),
                LastStartUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                RestartPending = table.Column<bool>(type: "bit", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ServerCollections", x => x.JobId);
                table.CheckConstraint("CK_ServerCollections_Failure", "[Failure] COLLATE Latin1_General_100_BIN2 IN ('Unreachable','AccessDenied','InvalidAnswer','EndpointMissing')");
                table.CheckConstraint("CK_ServerCollections_Inventory", "([CollectedUtc] IS NULL AND [OsName] IS NULL AND [OsEdition] IS NULL AND [Build] IS NULL AND [Revision] IS NULL AND [LastUpdateDate] IS NULL AND [LastStartUtc] IS NULL AND [RestartPending] IS NULL) OR ([Failure] IS NULL AND [CollectedUtc] IS NOT NULL AND LEN([OsName]) > 0 AND LEN([OsEdition]) > 0 AND [Build] > 0 AND [Revision] >= 0 AND [LastStartUtc] IS NOT NULL AND [RestartPending] IS NOT NULL)");
                table.CheckConstraint("CK_ServerCollections_RunId", "[RunId] <> '00000000-0000-0000-0000-000000000000'");
                table.ForeignKey(
                    name: "FK_ServerCollections_Jobs_JobId",
                    column: x => x.JobId,
                    principalSchema: "wsr",
                    principalTable: "Jobs",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ServerCollections_Servers_ServerId",
                    column: x => x.ServerId,
                    principalSchema: "wsr",
                    principalTable: "Servers",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateIndex(
            name: "IX_Servers_LastCollectionJobId",
            schema: "wsr",
            table: "Servers",
            column: "LastCollectionJobId");

        migrationBuilder.CreateIndex(
            name: "IX_ServerCollections_RunId",
            schema: "wsr",
            table: "ServerCollections",
            column: "RunId");

        migrationBuilder.CreateIndex(
            name: "IX_ServerCollections_ServerId",
            schema: "wsr",
            table: "ServerCollections",
            column: "ServerId");

        migrationBuilder.AddForeignKey(
            name: "FK_Servers_Jobs_LastCollectionJobId",
            schema: "wsr",
            table: "Servers",
            column: "LastCollectionJobId",
            principalSchema: "wsr",
            principalTable: "Jobs",
            principalColumn: "Id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_Servers_Jobs_LastCollectionJobId",
            schema: "wsr",
            table: "Servers");

        migrationBuilder.DropTable(
            name: "ServerCollections",
            schema: "wsr");

        migrationBuilder.DropIndex(
            name: "IX_Servers_LastCollectionJobId",
            schema: "wsr",
            table: "Servers");

        migrationBuilder.DropColumn(
            name: "LastCollectionJobId",
            schema: "wsr",
            table: "Servers");
    }
}
