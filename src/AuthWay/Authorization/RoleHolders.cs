namespace Kododo.AuthWay.Authorization;

/// <summary>Others than users and groups that have roles by name, such as applications of the server.</summary>
internal interface IRoleHolders
{
    Task RenameAsync(string oldName, string newName, CancellationToken cancellationToken);

    Task RemoveAsync(string name, CancellationToken cancellationToken);
}
