using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay;

internal static class ServiceCollectionExtensions
{
    /// <summary>
    /// Puts a service in front of the one registered so far, which keeps its lifetime under a key of its own.
    /// </summary>
    public static void Decorate<TService>(
        this IServiceCollection services, Func<IServiceProvider, TService?, TService> decorate)
        where TService : class
    {
        var key = new object();
        var inner = services.LastOrDefault(s => s.ServiceType == typeof(TService) && !s.IsKeyedService);
        if (inner is not null)
        {
            services.Remove(inner);
            services.Add(inner switch
            {
                { ImplementationInstance: { } instance } => new ServiceDescriptor(typeof(TService), key, instance),
                { ImplementationFactory: { } factory } =>
                    new ServiceDescriptor(typeof(TService), key, (provider, _) => factory(provider), inner.Lifetime),
                _ => new ServiceDescriptor(typeof(TService), key, inner.ImplementationType!, inner.Lifetime),
            });
        }

        services.Add(new ServiceDescriptor(
            typeof(TService),
            provider => decorate(provider, provider.GetKeyedService<TService>(key)),
            inner?.Lifetime ?? ServiceLifetime.Singleton));
    }

    /// <summary>Puts a subclass in the place of a service that is registered as itself; leaves another one alone.</summary>
    public static void Replace<TService, TSubclass>(this IServiceCollection services)
        where TService : class
        where TSubclass : class, TService
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            if (services[i].ServiceType != typeof(TService) || services[i].IsKeyedService)
                continue;
            if (services[i].ImplementationType == typeof(TService))
                services[i] = new ServiceDescriptor(typeof(TService), typeof(TSubclass), services[i].Lifetime);
            return;
        }
    }
}
