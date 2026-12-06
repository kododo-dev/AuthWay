using Kododo.AuthWay.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Kododo.AuthWay.Tests.Unit;

public class RegistrationTests
{
    [Fact]
    public void AddAuthWay_WithTheDefaultKey_UsesStringKeysAndIdentityRole()
    {
        var builder = WebApplication.CreateBuilder();

        builder.AddAuthWay<IdentityUser>();

        var types = Types(builder);
        Assert.Equal(typeof(IdentityUser), types.User);
        Assert.Equal(typeof(IdentityRole), types.Role);
        Assert.Equal(typeof(string), types.Key);
        Assert.False(types.Managed);
    }

    [Fact]
    public void AddAuthWay_WithAnOwnKey_UsesItsRole()
    {
        var builder = WebApplication.CreateBuilder();

        builder.AddAuthWay<IdentityUser<int>, int>();

        Assert.Equal(typeof(IdentityRole<int>), Types(builder).Role);
    }

    [Fact]
    public void AddAuthWay_Twice_Throws()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddAuthWay<IdentityUser>();

        Assert.Throws<InvalidOperationException>(() => builder.AddAuthWay<IdentityUser>());
    }

    [Fact]
    public void AddAuthWay_KeepingTheUsers_NeedsADatabase()
    {
        var builder = WebApplication.CreateBuilder();

        var error = Assert.Throws<InvalidOperationException>(() => builder.AddAuthWay(_ => { }));

        Assert.Contains("storage package", error.Message);
    }

    [Fact]
    public void AddAuthWay_KeepingTheUsers_RegistersIdentityForAuthWayUser()
    {
        var builder = WebApplication.CreateBuilder();

        var authWay = builder.AddAuthWay(x => x.UseDatabase((_, _, _) => { }));

        Assert.True(Types(builder).Managed);
        Assert.Equal(typeof(AuthWayUser), authWay.Identity!.UserType);
        Assert.Equal(typeof(AuthWayRole), authWay.Identity.RoleType);
    }

    [Fact]
    public void WithoutIdentityInTheApplication_TheDirectoryExplainsWhatIsMissing()
    {
        var builder = WebApplication.CreateBuilder();
        builder.AddAuthWay<IdentityUser>();
        using var scope = builder.Services.BuildServiceProvider().CreateScope();

        var error = Assert.Throws<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IUserDirectory>());

        Assert.Contains("AddIdentity", error.Message);
    }

    private static AuthWayTypes Types(WebApplicationBuilder builder) =>
        builder.Services.BuildServiceProvider().GetRequiredService<AuthWayTypes>();
}
