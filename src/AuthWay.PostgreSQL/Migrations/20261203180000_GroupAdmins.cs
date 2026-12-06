using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kododo.AuthWay.PostgreSQL.Migrations;

/// <summary>Administrators of groups.</summary>
[DbContext(typeof(AuthWayDbContext<>))]
[Migration("20261203180000_GroupAdmins")]
internal sealed class GroupAdmins<TKey> : Migration
{
    private const string Schema = AuthWayDbContext<int>.Schema;

    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AddColumn<bool>(
            name: "IsAdmin", schema: Schema, table: "GroupMembers", type: "boolean", nullable: false, defaultValue: false);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "IsAdmin", schema: Schema, table: "GroupMembers");
}
