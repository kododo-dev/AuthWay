using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kododo.AuthWay.PostgreSQL.Migrations.Server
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    App = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    Session = table.Column<string>(type: "character varying(64)", unicode: false, maxLength: 64, nullable: false),
                    Tries = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
                    Session = table.Column<string>(type: "character varying(64)", unicode: false, maxLength: 64, nullable: false),
                    App = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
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
