using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Kododo.AuthWay.SqlServer.Tests;

/// <summary>
/// The hand-written generic migrations and snapshot, closed over each kind of key, without a database: the snapshot
/// matches the model, and the script has the key's column type.
/// </summary>
public class MigrationsTests
{
    private const string NoDatabase = "Server=localhost;Database=unused;TrustServerCertificate=true";

    [Fact] public void Snapshot_MatchesTheModel_ForStringKeys() => AssertNoPendingChanges<string>();
    [Fact] public void Snapshot_MatchesTheModel_ForGuidKeys() => AssertNoPendingChanges<Guid>();
    [Fact] public void Snapshot_MatchesTheModel_ForIntKeys() => AssertNoPendingChanges<int>();
    [Fact] public void Snapshot_MatchesTheModel_ForLongKeys() => AssertNoPendingChanges<long>();

    [Theory]
    [InlineData(typeof(string), "[UserId] nvarchar(450) NOT NULL")]
    [InlineData(typeof(Guid), "[UserId] uniqueidentifier NOT NULL")]
    [InlineData(typeof(int), "[UserId] int NOT NULL")]
    public void Script_HasTheKeysColumnType(Type key, string column)
    {
        var script = (string)typeof(MigrationsTests)
            .GetMethod(nameof(Script), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(key)
            .Invoke(null, null)!;

        Assert.Contains(column, script);
        Assert.Contains("CREATE TABLE [authway].[Groups]", script);
        Assert.Contains("[authway].[__EFMigrationsHistory]", script);
    }

    [Fact]
    public void Migrations_AreFound_ByIdAndName()
    {
        var (services, context) = Contexts.Create<Guid>(NoDatabase);
        using var _ = services;

        var migrations = context.GetService<IMigrationsAssembly>();

        Assert.Equal(["20261201120000_Init", "20261202120000_Access", "20261202180000_Sessions", "20261203120000_Settings", "20261203180000_GroupAdmins"], migrations.Migrations.Keys);
        Assert.Equal("20261201120000_Init", migrations.FindMigrationId("Init"));
        Assert.Equal(typeof(Migrations.Init<Guid>), migrations.Migrations["20261201120000_Init"].AsType());
    }

    private static void AssertNoPendingChanges<TKey>() where TKey : IEquatable<TKey>
    {
        var (services, context) = Contexts.Create<TKey>(NoDatabase);
        using var _ = services;

        Assert.False(context.Database.HasPendingModelChanges());
    }

    private static string Script<TKey>() where TKey : IEquatable<TKey>
    {
        var (services, context) = Contexts.Create<TKey>(NoDatabase);
        using var _ = services;
        return context.GetService<IMigrator>().GenerateScript();
    }
}
