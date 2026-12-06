using Kododo.AuthWay.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kododo.AuthWay.SqlServer.Migrations;

/// <summary>Sessions and security events.</summary>
[DbContext(typeof(AuthWayDbContext<>))]
[Migration("20261202180000_Sessions")]
internal sealed class Sessions<TKey> : Migration
{
    private const string Schema = AuthWayDbContext<int>.Schema;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Sessions",
            schema: Schema,
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                UserId = table.Column<TKey>(maxLength: typeof(TKey) == typeof(string) ? 450 : null, nullable: false),
                KeyHash = table.Column<byte[]>(type: "varbinary(32)", maxLength: 32, nullable: false),
                Ticket = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                LastSeenAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                IpAddress = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                UserAgent = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
            },
            constraints: table => table.PrimaryKey("PK_Sessions", x => x.Id));

        migrationBuilder.CreateTable(
            name: "SecurityEvents",
            schema: Schema,
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                Time = table.Column<DateTime>(type: "datetime2", nullable: false),
                Type = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                UserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                ActorId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: true),
                ActorName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                IpAddress = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                UserAgent = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                Details = table.Column<string>(type: "nvarchar(max)", nullable: true),
            },
            constraints: table => table.PrimaryKey("PK_SecurityEvents", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_Sessions_KeyHash", schema: Schema, table: "Sessions", column: "KeyHash", unique: true);
        migrationBuilder.CreateIndex(name: "IX_Sessions_UserId", schema: Schema, table: "Sessions", column: "UserId");
        migrationBuilder.CreateIndex(name: "IX_Sessions_ExpiresAt", schema: Schema, table: "Sessions", column: "ExpiresAt");
        migrationBuilder.CreateIndex(name: "IX_SecurityEvents_Time", schema: Schema, table: "SecurityEvents", column: "Time");
        migrationBuilder.CreateIndex(name: "IX_SecurityEvents_UserId_Time", schema: Schema, table: "SecurityEvents", columns: ["UserId", "Time"]);
        migrationBuilder.CreateIndex(name: "IX_SecurityEvents_ActorId_Time", schema: Schema, table: "SecurityEvents", columns: ["ActorId", "Time"]);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "SecurityEvents", schema: Schema);
        migrationBuilder.DropTable(name: "Sessions", schema: Schema);
    }
}
