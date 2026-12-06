using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kododo.AuthWay.SqlServer.Migrations;

/// <summary>
/// The first AuthWay tables: the group tree and group membership. Written by hand and generic over the type of the
/// user's key; <see cref="GenericMigrationsAssembly"/> closes it over the key of the application's users.
/// </summary>
[DbContext(typeof(AuthWayDbContext<>))]
[Migration("20261201120000_Init")]
internal sealed class Init<TKey> : Migration
{
    private const string Schema = AuthWayDbContext<int>.Schema;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(Schema);

        migrationBuilder.CreateTable(
            name: "Groups",
            schema: Schema,
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                Path = table.Column<string>(type: "varchar(1700)", unicode: false, maxLength: 1700, nullable: false),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Groups", x => x.Id);
                table.ForeignKey(
                    name: "FK_Groups_Groups_ParentId",
                    column: x => x.ParentId,
                    principalSchema: Schema,
                    principalTable: "Groups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "GroupMembers",
            schema: Schema,
            columns: table => new
            {
                GroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                // The provider's type for the key: e.g. nvarchar(450) for string, uniqueidentifier for Guid, int for int.
                UserId = table.Column<TKey>(nullable: false, maxLength: typeof(TKey) == typeof(string) ? 450 : null),
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GroupMembers", x => new { x.GroupId, x.UserId });
                table.ForeignKey(
                    name: "FK_GroupMembers_Groups_GroupId",
                    column: x => x.GroupId,
                    principalSchema: Schema,
                    principalTable: "Groups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_Groups_ParentId", schema: Schema, table: "Groups", column: "ParentId");
        migrationBuilder.CreateIndex(name: "IX_Groups_Path", schema: Schema, table: "Groups", column: "Path");
        migrationBuilder.CreateIndex(name: "IX_GroupMembers_UserId", schema: Schema, table: "GroupMembers", column: "UserId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "GroupMembers", schema: Schema);
        migrationBuilder.DropTable(name: "Groups", schema: Schema);
    }
}
