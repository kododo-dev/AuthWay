using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Settings;
using Kododo.Reiho.AspNetCore.API;
using Microsoft.Extensions.DependencyInjection;

namespace Kododo.AuthWay.UI.API.Apps;

internal sealed class Server(PanelOptions options, IServiceProvider services)
{
    public bool IsOn => options.Applications && services.GetService<IServerAdmin>() is not null;

    public Task<T> Call<T>(Func<IServerAdmin, Task<T>> action) => IsOn
        ? Failures.Translate(() => action(services.GetRequiredService<IServerAdmin>()))
        : throw RequestException.NotFound("The panel does not manage applications here.");

    public Task Call(Func<IServerAdmin, Task> action) => Call(async admin =>
    {
        await action(admin);
        return true;
    });
}

internal record GetApps : IRequest<AppSummary[]>;

internal sealed class GetAppsHandler(Server server) : IRequestHandler<GetApps, AppSummary[]>
{
    public Task<AppSummary[]> HandleAsync(GetApps request, CancellationToken cancellationToken) =>
        server.Call(async s => (await s.GetAppsAsync(cancellationToken)).ToArray());
}

internal record GetApp(string Id) : IRequest<AppDetails>;

internal sealed class GetAppHandler(Server server) : IRequestHandler<GetApp, AppDetails>
{
    public Task<AppDetails> HandleAsync(GetApp request, CancellationToken cancellationToken) =>
        server.Call(s => s.GetAppAsync(request.Id, cancellationToken));
}

internal record GetAppUsers(string Id, int Page, int PageSize) : IRequest<AppUsers>;

internal sealed record AppUsers(AppUserInfo[] Items, int Total);

/// <param name="Name"><c>null</c> for a user who does not exist any more.</param>
internal sealed record AppUserInfo(string UserId, string? Name, DateTimeOffset? AllowedAt, DateTimeOffset? LastUsedAt);

internal sealed class GetAppUsersHandler(Server server, Directory directory) : IRequestHandler<GetAppUsers, AppUsers>
{
    public async Task<AppUsers> HandleAsync(GetAppUsers request, CancellationToken cancellationToken)
    {
        var (items, total) = await server.Call(s => s.GetAppUsersAsync(request.Id, request.Page, request.PageSize, cancellationToken));
        var users = new List<AppUserInfo>();
        foreach (var item in items)
            users.Add(new AppUserInfo(item.UserId, await AppNames.FindAsync(directory, item.UserId, cancellationToken), item.AllowedAt, item.LastUsedAt));
        return new AppUsers([.. users], total);
    }
}

internal static class AppNames
{
    public static async Task<string?> FindAsync(Directory directory, string userId, CancellationToken cancellationToken)
    {
        try
        {
            var user = (await directory.Users.GetUserAsync(userId, cancellationToken))?.User;
            return user?.UserName ?? user?.Email;
        }
        catch (DirectoryException)
        {
            return null;
        }
    }
}

internal record CreateApp(string ClientId, string Name, string Kind, string? RedirectUri) : IRequest<CreatedApp>;

internal sealed record CreatedApp(string Id, string? Secret);

internal sealed class CreateAppHandler(Server server) : IRequestHandler<CreateApp, CreatedApp>
{
    public async Task<CreatedApp> HandleAsync(CreateApp request, CancellationToken cancellationToken)
    {
        var (id, secret) = await server.Call(s => s.CreateAppAsync(
            new NewApp(request.ClientId ?? "", request.Name ?? "", request.Kind ?? "", request.RedirectUri), cancellationToken));
        return new CreatedApp(id, secret);
    }
}

internal record SaveApp(
    string Id, string Name, string[]? RedirectUris, string[]? PostLogoutRedirectUris, string[]? Scopes, bool AllowRefreshTokens,
    bool RequireConsent, string? BackChannelLogoutUri) : IRequest;

internal sealed class SaveAppHandler(Server server) : IRequestHandler<SaveApp>
{
    public Task HandleAsync(SaveApp request, CancellationToken cancellationToken) => server.Call(s => s.SaveAppAsync(
        request.Id,
        new AppSettings(
            request.Name ?? "", request.RedirectUris ?? [], request.PostLogoutRedirectUris ?? [], request.Scopes ?? [],
            request.AllowRefreshTokens, request.RequireConsent, request.BackChannelLogoutUri),
        cancellationToken));
}

internal record SetAppEnabled(string Id, bool Enabled) : IRequest;

internal sealed class SetAppEnabledHandler(Server server) : IRequestHandler<SetAppEnabled>
{
    public Task HandleAsync(SetAppEnabled request, CancellationToken cancellationToken) =>
        server.Call(s => s.SetAppEnabledAsync(request.Id, request.Enabled, cancellationToken));
}

internal record DeleteApp(string Id) : IRequest;

internal sealed class DeleteAppHandler(Server server) : IRequestHandler<DeleteApp>
{
    public Task HandleAsync(DeleteApp request, CancellationToken cancellationToken) =>
        server.Call(s => s.DeleteAppAsync(request.Id, cancellationToken));
}

internal record CreateAppSecret(string Id, int Months) : IRequest<CreatedSecret>;

internal sealed record CreatedSecret(string Secret);

internal sealed class CreateAppSecretHandler(Server server) : IRequestHandler<CreateAppSecret, CreatedSecret>
{
    public async Task<CreatedSecret> HandleAsync(CreateAppSecret request, CancellationToken cancellationToken) =>
        new(await server.Call(s => s.CreateSecretAsync(request.Id, request.Months, cancellationToken)));
}

internal record DeleteAppSecret(string Id, string SecretId) : IRequest;

internal sealed class DeleteAppSecretHandler(Server server) : IRequestHandler<DeleteAppSecret>
{
    public Task HandleAsync(DeleteAppSecret request, CancellationToken cancellationToken) =>
        server.Call(s => s.DeleteSecretAsync(request.Id, request.SecretId, cancellationToken));
}

internal record RevokeAppUser(string Id, string UserId) : IRequest;

internal sealed class RevokeAppUserHandler(Server server, Directory directory, IServiceProvider services) : IRequestHandler<RevokeAppUser>
{
    public Task HandleAsync(RevokeAppUser request, CancellationToken cancellationToken) => server.Call(async _ =>
    {
        await services.GetRequiredService<IConnectedApps>().RevokeAsync(
            request.UserId, await AppNames.FindAsync(directory, request.UserId, cancellationToken), request.Id, cancellationToken);
    });
}

internal record RevokeAppUsers(string Id) : IRequest;

internal sealed class RevokeAppUsersHandler(Server server) : IRequestHandler<RevokeAppUsers>
{
    public Task HandleAsync(RevokeAppUsers request, CancellationToken cancellationToken) =>
        server.Call(s => s.RevokeUsersAsync(request.Id, cancellationToken));
}

/// <summary>The roles of an application that calls APIs on its own; it has their permissions.</summary>
internal record SetAppRoles(string Id, string[] Roles) : IRequest;

internal sealed class SetAppRolesHandler(Server server) : IRequestHandler<SetAppRoles>
{
    public Task HandleAsync(SetAppRoles request, CancellationToken cancellationToken) =>
        server.Call(s => s.SetAppRolesAsync(request.Id, request.Roles ?? [], cancellationToken));
}

internal record GetApis : IRequest<ApiList>;

internal sealed class GetApisHandler(Server server) : IRequestHandler<GetApis, ApiList>
{
    public Task<ApiList> HandleAsync(GetApis request, CancellationToken cancellationToken) =>
        server.Call(s => s.GetApisAsync(cancellationToken));
}

internal record SaveApi(
    string Name, bool IsNew, string? Title, ApiScope[]? Scopes, string[]? Permissions, string? Mode, int? AccessTokenMinutes) : IRequest;

internal sealed class SaveApiHandler(Server server) : IRequestHandler<SaveApi>
{
    public Task HandleAsync(SaveApi request, CancellationToken cancellationToken) => server.Call(s => s.SaveApiAsync(
        new ApiSettings(
            request.Name ?? "", request.Title, request.Scopes ?? [], request.Permissions ?? [], request.Mode, request.AccessTokenMinutes),
        request.IsNew,
        cancellationToken));
}

internal record DeleteApi(string Name) : IRequest;

internal sealed class DeleteApiHandler(Server server) : IRequestHandler<DeleteApi>
{
    public Task HandleAsync(DeleteApi request, CancellationToken cancellationToken) =>
        server.Call(s => s.DeleteApiAsync(request.Name, cancellationToken));
}

internal record GetKeys : IRequest<KeyList>;

internal sealed class GetKeysHandler(Server server) : IRequestHandler<GetKeys, KeyList>
{
    public Task<KeyList> HandleAsync(GetKeys request, CancellationToken cancellationToken) =>
        server.Call(s => s.GetKeysAsync(cancellationToken));
}

internal record CreateKey : IRequest;

internal sealed class CreateKeyHandler(Server server) : IRequestHandler<CreateKey>
{
    public Task HandleAsync(CreateKey request, CancellationToken cancellationToken) =>
        server.Call(s => s.CreateKeyAsync(cancellationToken));
}
