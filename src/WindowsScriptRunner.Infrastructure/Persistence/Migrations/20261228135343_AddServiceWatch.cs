using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WindowsScriptRunner.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddServiceWatch : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ServiceWatch",
            schema: "wsr",
            columns: table => new
            {
                Id = table.Column<byte>(type: "tinyint", nullable: false),
                WatchedServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SecondServerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                SavedBy = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                UpdatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: false),
                LastCheckUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                LastResult = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                LastAnsweredUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                LastProcessCreatedUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                LastStartSeenUtc = table.Column<DateTimeOffset>(type: "datetimeoffset(7)", nullable: true),
                LastStartDecision = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: true),
                RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ServiceWatch", x => x.Id);
                table.CheckConstraint("CK_ServiceWatch_LastCheck", "([LastCheckUtc] IS NULL AND [LastResult] IS NULL AND [LastAnsweredUtc] IS NULL AND [LastProcessCreatedUtc] IS NULL AND [LastStartSeenUtc] IS NULL) OR ([LastCheckUtc] IS NOT NULL AND [LastResult] IS NOT NULL AND [LastResult] COLLATE Latin1_General_100_BIN2 IN ('Running','Stopped','Unknown','Unreachable','AccessDenied','InvalidAnswer','EndpointMissing','Blocked','Failed'))");
                table.CheckConstraint("CK_ServiceWatch_LastStart", "([LastStartSeenUtc] IS NULL AND [LastStartDecision] IS NULL) OR ([LastStartSeenUtc] IS NOT NULL AND [LastProcessCreatedUtc] IS NOT NULL AND [LastStartDecision] IS NOT NULL AND [LastStartDecision] COLLATE Latin1_General_100_BIN2 IN ('OnlyWatched','TooLate'))");
                table.CheckConstraint("CK_ServiceWatch_OnlyRow", "[Id] = 1");
                table.CheckConstraint("CK_ServiceWatch_Servers", "[WatchedServerId] <> [SecondServerId]");
                table.ForeignKey(
                    name: "FK_ServiceWatch_Servers_SecondServerId",
                    column: x => x.SecondServerId,
                    principalSchema: "wsr",
                    principalTable: "Servers",
                    principalColumn: "Id");
                table.ForeignKey(
                    name: "FK_ServiceWatch_Servers_WatchedServerId",
                    column: x => x.WatchedServerId,
                    principalSchema: "wsr",
                    principalTable: "Servers",
                    principalColumn: "Id");
            });

        migrationBuilder.CreateIndex(
            name: "IX_ServiceWatch_SecondServerId",
            schema: "wsr",
            table: "ServiceWatch",
            column: "SecondServerId");

        migrationBuilder.CreateIndex(
            name: "IX_ServiceWatch_WatchedServerId",
            schema: "wsr",
            table: "ServiceWatch",
            column: "WatchedServerId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ServiceWatch",
            schema: "wsr");
    }
}
