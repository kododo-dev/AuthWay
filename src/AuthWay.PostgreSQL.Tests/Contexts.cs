using Kododo.AuthWay.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kododo.AuthWay.PostgreSQL.Tests;

internal static class Contexts
{
    /// <summary>AuthWay's context as an application with users keyed by <typeparamref name="TKey"/> gets it.</summary>
    public static (ServiceProvider Services, AuthWayDbContext<TKey> Context) Create<TKey>(string connectionString)
        where TKey : IEquatable<TKey>
    {
        var builder = Host.CreateApplicationBuilder();
        builder.AddAuthWay<IdentityUser<TKey>, TKey>(x => x.UsePostgreSql(connectionString));
        var services = builder.Services.BuildServiceProvider();
        var context = services.CreateScope().ServiceProvider.GetRequiredService<AuthWayDbContext<TKey>>();
        return (services, context);
    }
}
