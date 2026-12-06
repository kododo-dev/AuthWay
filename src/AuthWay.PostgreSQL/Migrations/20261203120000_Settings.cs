using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kododo.AuthWay.PostgreSQL.Migrations;

/// <summary>Settings changed in the panel.</summary>
[DbContext(typeof(AuthWayDbContext<>))]
[Migration("20261203120000_Settings")]
internal sealed class Settings<TKey> : Migration
{
    private const string Schema = AuthWayDbContext<int>.Schema;

    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.CreateTable(
            name: "Settings",
            schema: Schema,
            columns: table => new
            {
                Key = table.Column<string>(type: "character varying(64)", unicode: false, maxLength: 64, nullable: false),
                Value = table.Column<string>(type: "text", nullable: false),
            },
            constraints: table => table.PrimaryKey("PK_Settings", x => x.Key));

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "Settings", schema: Schema);
}
