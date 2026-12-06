using System.Net;
using Xunit;

namespace Kododo.AuthWay.Tests.Integration;

/// <summary>The panel runs in Way.Shell: the shell's page, the panel's module, and the shell's protection.</summary>
public class ShellTests
{
    [Fact]
    public async Task Page_IsTheShellWithThePanelsModule()
    {
        await using var app = await TestApp.StartAsync();

        var html = await app.Client.GetStringAsync("/auth/");

        Assert.Contains("""<base href="/auth/">""", html);
        Assert.Contains("\"moduleUrl\":\"/auth/_way/way.js?v=", html);
        Assert.Contains("\"apiBase\":\"/auth/api\"", html);
        Assert.Contains("<title>Users</title>", html);
    }

    [Fact]
    public async Task Module_IsServedFromThePanelsAssembly()
    {
        await using var app = await TestApp.StartAsync();

        var module = await app.Client.GetAsync("/auth/_way/way.js");

        Assert.Equal(HttpStatusCode.OK, module.StatusCode);
        Assert.Contains(
            $"contract:{Kododo.Way.Shell.WayShellContract.Version}",
            (await module.Content.ReadAsStringAsync()).Replace(" ", ""));
    }

    [Theory]
    [InlineData("/auth/")]
    [InlineData("/auth/_way/way.js")]
    public async Task WithoutADecisionOnAuthorization_ItIsForbidden_OutsideDevelopment(string url)
    {
        await using var app = await TestApp.StartAsync(decide: _ => { });

        Assert.Equal(HttpStatusCode.Forbidden, (await app.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.PostAsync("GetUsers")).StatusCode);
    }
}
