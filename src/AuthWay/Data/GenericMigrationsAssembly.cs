using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Kododo.AuthWay.Data;

/// <summary>
/// Finds the migrations and the model snapshot of a generic context such as <see cref="AuthWayDbContext{TKey}"/>.
/// They are generic classes marked with <c>[DbContext(typeof(AuthWayDbContext&lt;&gt;))]</c>; this closes them over
/// the context's type arguments, so one set of migrations serves users with any type of key.
/// </summary>
/// <remarks>Non-generic migrations of a non-generic context are found as by EF Core's own implementation.</remarks>
internal sealed class GenericMigrationsAssembly : IMigrationsAssembly
{
    private readonly IMigrationsIdGenerator _idGenerator;
    private readonly Type _contextType;
    private readonly Type _contextDefinition;
    private readonly Type[] _typeArguments;
    private readonly Lazy<IReadOnlyDictionary<string, TypeInfo>> _migrations;
    private readonly Lazy<ModelSnapshot?> _snapshot;

    public GenericMigrationsAssembly(
        ICurrentDbContext currentContext,
        IDbContextOptions options,
        IMigrationsIdGenerator idGenerator)
    {
        _idGenerator = idGenerator;
        _contextType = currentContext.Context.GetType();
        _contextDefinition = _contextType.IsGenericType ? _contextType.GetGenericTypeDefinition() : _contextType;
        _typeArguments = _contextType.IsGenericType ? _contextType.GetGenericArguments() : [];

        var assemblyName = RelationalOptionsExtension.Extract(options).MigrationsAssembly;
        Assembly = assemblyName is null ? _contextType.Assembly : Assembly.Load(new AssemblyName(assemblyName));

        _migrations = new(FindMigrations);
        _snapshot = new(FindSnapshot);
    }

    public Assembly Assembly { get; }

    public IReadOnlyDictionary<string, TypeInfo> Migrations => _migrations.Value;

    public ModelSnapshot? ModelSnapshot => _snapshot.Value;

    public string? FindMigrationId(string nameOrId) =>
        Migrations.Keys.FirstOrDefault(id =>
            string.Equals(id, nameOrId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(_idGenerator.GetName(id), nameOrId, StringComparison.OrdinalIgnoreCase));

    public Migration CreateMigration(TypeInfo migrationClass, string activeProvider)
    {
        var migration = (Migration)Activator.CreateInstance(migrationClass.AsType())!;
        migration.ActiveProvider = activeProvider;
        return migration;
    }

#if NET11_0_OR_GREATER
    /// <summary>Migrations added at run time are not supported: AuthWay's come from its storage packages.</summary>
    public void AddMigrations(Assembly additionalMigrationsAssembly) =>
        throw new NotSupportedException("AuthWay does not support adding migrations at run time.");
#endif

    private IReadOnlyDictionary<string, TypeInfo> FindMigrations()
    {
        var migrations = new SortedList<string, TypeInfo>(StringComparer.Ordinal);
        foreach (var type in ForThisContext(typeof(Migration)))
        {
            var id = type.GetCustomAttribute<MigrationAttribute>()?.Id;
            if (id is not null)
                migrations.Add(id, type.GetTypeInfo());
        }
        return migrations;
    }

    private ModelSnapshot? FindSnapshot()
    {
        var snapshot = ForThisContext(typeof(ModelSnapshot)).FirstOrDefault();
        return snapshot is null ? null : (ModelSnapshot)Activator.CreateInstance(snapshot)!;
    }

    /// <summary>The closed types deriving from <paramref name="baseType"/> that belong to this context.</summary>
    private IEnumerable<Type> ForThisContext(Type baseType)
    {
        foreach (var type in Assembly.GetTypes())
        {
            if (type.IsAbstract || !baseType.IsAssignableFrom(type))
                continue;
            if (type.GetCustomAttribute<DbContextAttribute>()?.ContextType != _contextDefinition)
                continue;

            if (!type.IsGenericTypeDefinition)
                yield return type;
            else if (type.GetGenericArguments().Length == _typeArguments.Length)
                yield return type.MakeGenericType(_typeArguments);
        }
    }
}
