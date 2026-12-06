using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kododo.AuthWay.PostgreSQL.Migrations.Server
{
    /// <inheritdoc />
    public partial class ServerApis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ServerApis",
                schema: "authway",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(100)", unicode: false, maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ServerApis", x => x.Name);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ServerApis",
                schema: "authway");
        }
    }
}
