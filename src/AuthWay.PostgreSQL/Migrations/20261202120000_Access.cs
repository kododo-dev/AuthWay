using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kododo.AuthWay.PostgreSQL.Migrations;

/// <summary>The permissions of roles, the roles of groups, and a description of groups.</summary>
[DbContext(typeof(AuthWayDbContext<>))]
[Migration("20261202120000_Access")]
internal sealed class Access<TKey> : Migration
{
    private const string Schema = AuthWayDbContext<int>.Schema;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Description",
            schema: Schema,
            table: "Groups",
            type: "character varying(1000)",
            maxLength: 1000,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "GroupRoles",
            schema: Schema,
            columns: table => new
            {
                GroupId = table.Column<Guid>(type: "uuid", nullable: false),
                RoleId = table.Column<TKey>(nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GroupRoles", x => new { x.GroupId, x.RoleId });
                table.ForeignKey(
                    name: "FK_GroupRoles_Groups_GroupId",
                    column: x => x.GroupId,
                    principalSchema: Schema,
                    principalTable: "Groups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "RolePermissions",
            schema: Schema,
            columns: table => new
            {
                RoleId = table.Column<TKey>(nullable: false),
                Permission = table.Column<string>(type: "character varying(128)", unicode: false, maxLength: 128, nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_RolePermissions", x => new { x.RoleId, x.Permission }));

        migrationBuilder.CreateIndex(name: "IX_GroupRoles_RoleId", schema: Schema, table: "GroupRoles", column: "RoleId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "RolePermissions", schema: Schema);
        migrationBuilder.DropTable(name: "GroupRoles", schema: Schema);
        migrationBuilder.DropColumn(name: "Description", schema: Schema, table: "Groups");
    }
}
