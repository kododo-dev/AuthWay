using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kododo.AuthWay.SqlServer.Migrations.Server
{
    /// <inheritdoc />
    public partial class ServerLogout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ServerLogouts",
                schema: "authway",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    App = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    Session = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Tries = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    NextAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerLogouts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ServerSessions",
                schema: "authway",
                columns: table => new
                {
                    Session = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    App = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    UsedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerSessions", x => new { x.Session, x.App });
                });

            migrationBuilder.CreateIndex(
                name: "IX_ServerLogouts_NextAt",
                schema: "authway",
                table: "ServerLogouts",
                column: "NextAt");

            migrationBuilder.CreateIndex(
                name: "IX_ServerSessions_App",
                schema: "authway",
                table: "ServerSessions",
                column: "App");

            migrationBuilder.CreateIndex(
                name: "IX_ServerSessions_UsedAt",
                schema: "authway",
                table: "ServerSessions",
                column: "UsedAt");

            migrationBuilder.CreateIndex(
                name: "IX_ServerSessions_UserId",
                schema: "authway",
                table: "ServerSessions",
                column: "UserId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServerLogouts",
                schema: "authway");

            migrationBuilder.DropTable(
                name: "ServerSessions",
                schema: "authway");
        }
    }
}
