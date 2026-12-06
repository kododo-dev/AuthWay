using System.Text.Json;
using System.Text.RegularExpressions;
using Kododo.AuthWay.Identity;
using Kododo.AuthWay.Settings;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Kododo.AuthWay.Account;

/// <summary>Extension methods for the account pages.</summary>
public static class AccountExtensions
{
    /// <summary>
    /// Adds the account pages: sign-in, password reset, two-factor authentication, passkeys and the user's own
    /// profile. Map them with <see cref="MapAuthWayAccount"/>. Identity needs its sign-in manager and cookies; emails
    /// need an <see cref="IEmailSender{TUser}"/>, for texts of the application, or the
    /// <see cref="Microsoft.AspNetCore.Identity.UI.Services.IEmailSender"/>, for those of AuthWay; without one the
    /// pages leave out what needs email.
    /// </summary>
    /// <param name="builder">The AuthWay builder.</param>
    /// <param name="configure">Configures the pages.</param>
    /// <returns>The same builder instance for method chaining.</returns>
    public static AuthWayBuilder AddAccountPages(this AuthWayBuilder builder, Action<AccountOptions>? configure = null)
    {
        var options = new AccountOptions();
        configure?.Invoke(options);
        options.Path = "/" + options.Path.Trim('/');
        if (options.Path == "/")
            throw new ArgumentException("The account pages need a path of their own.", nameof(configure));
        if (!Regex.IsMatch(options.AccentColor, @"\A#[0-9a-fA-F]{6}\z"))
            throw new ArgumentException("The accent color must be written as #rrggbb.", nameof(configure));
        options.PublicUrl = string.IsNullOrWhiteSpace(options.PublicUrl) ? null : options.PublicUrl.Trim().TrimEnd('/');
        if (options.PublicUrl is { } publicUrl
            && !(Uri.TryCreate(publicUrl, UriKind.Absolute, out var address) && address.Scheme is "https" or "http"))
            throw new ArgumentException("The public URL must be a whole address, such as https://app.example.com.", nameof(configure));
        if (options.EmailsPerAddress < 1 || options.RequestsPerClient < 1 || options.LimitWindow <= TimeSpan.Zero)
            throw new ArgumentException("The limits of emails must be at least 1, in a time longer than zero.", nameof(configure));

        var services = builder.Services;
        var types = builder.Types;
        services.AddSingleton(options);
        services.AddSingleton<IAccountSettings>(options);
        services.AddSingleton<AccountTexts>();
        services.AddScoped<AccountMailer>();
        services.AddSingleton<NoticeLinks>();
        services.AddSingleton<KnownDevices>();
        services.AddSingleton<AccountLimits>();
        services.AddSingleton<HostFilteringCheck>();
        services.AddSingleton<IHostedService>(p => ActivatorUtilities.CreateInstance<LinkAddressCheck>(p, types.User));
        services.AddSingleton(typeof(IAccountNotices), typeof(AccountNotices<,>).MakeGenericType(types.User, types.Key));
        services.AddDataProtection();
        var implementation = typeof(AccountService<,>).MakeGenericType(types.User, types.Key);
        services.AddScoped(implementation);
        services.AddScoped(typeof(IAccountService), p => p.GetRequiredService(implementation));
        services.AddScoped(typeof(IAccountLinks), p => p.GetRequiredService(implementation));
        AddTokenProviders(services, types.User);

        if (options.FirstAdminRole is not null)
        {
            services.AddSingleton(
                typeof(FirstAdmin),
                typeof(FirstAdmin<,,>).MakeGenericType(types.User, types.Role, types.Key));
            services.AddSingleton<IHostedService>(p => p.GetRequiredService<FirstAdmin>());
        }

        services.PostConfigure<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme, cookie =>
        {
            // In place of the defaults of Identity and the framework; the application's own pages stay.
            cookie.LoginPath = Or(cookie.LoginPath, "/Account/Login", "/login");
            cookie.LogoutPath = Or(cookie.LogoutPath, "/Account/Logout", "/logout");
            cookie.AccessDeniedPath = Or(cookie.AccessDeniedPath, "/Account/AccessDenied", "/access-denied");

            PathString Or(PathString path, string standard, string page) =>
                path.HasValue && !path.Equals(standard, StringComparison.OrdinalIgnoreCase) ? path : options.Path + page;
        });

        var pages = services.AddRazorPages(o => o.Conventions.AddAreaFolderRouteModelConvention("AuthWay", "/", model =>
        {
            foreach (var selector in model.Selectors)
            {
                if (selector.AttributeRouteModel is { Template: { } template } route && (template.Trim('/') == "account" || template.TrimStart('/').StartsWith("account/", StringComparison.Ordinal)))
                    route.Template = options.Path[1..] + template.TrimStart('/')["account".Length..];
            }
        }));
        var assembly = typeof(AccountExtensions).Assembly;
        if (pages.PartManager.ApplicationParts.All(p => p.Name != assembly.GetName().Name))
            pages.AddApplicationPart(assembly);
        return builder;
    }

    /// <summary>Maps the account pages, together with the application's own Razor Pages, if any.</summary>
    public static IEndpointRouteBuilder MapAuthWayAccount(this IEndpointRouteBuilder endpoints)
    {
        var options = endpoints.ServiceProvider.GetService<AccountOptions>()
            ?? throw new InvalidOperationException("Call AddAccountPages in AddAuthWay first.");
        endpoints.MapRazorPages();
        var script = Read("account.js");
        var style = Read("account.css").Replace("/*colors*/", Accent.Css(options.AccentColor));
        endpoints.MapGet(options.Path + "/assets/account.js", () => Results.Text(script, "text/javascript")).AllowAnonymous();
        endpoints.MapGet(options.Path + "/assets/account.css", () => Results.Text(style, "text/css")).AllowAnonymous();
        foreach (var font in new[] { "inter-latin-wght-normal.woff2", "inter-latin-ext-wght-normal.woff2" })
        {
            var bytes = ReadBytes(font);
            endpoints.MapGet($"{options.Path}/assets/{font}", (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "public, max-age=2592000";
                return Results.Bytes(bytes, "font/woff2");
            }).AllowAnonymous();
        }
        MapImpersonation(endpoints, options);
        return endpoints;
    }

    private static void MapImpersonation(IEndpointRouteBuilder endpoints, AccountOptions options)
    {
        var bar = Read("impersonation.js");
        // Also in pages of the application: <script src="/account/impersonation.js" defer></script>
        endpoints.MapGet(options.Path + "/impersonation.js", (HttpContext context, AccountTexts texts) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (context.GetImpersonation() is not { } impersonation)
                return Results.Text("", "text/javascript");
            var data = new
            {
                action = $"{context.Request.PathBase}{options.Path}/impersonation/end",
                seconds = Math.Max(1, (int)Math.Ceiling((impersonation.EndsAt - DateTimeOffset.UtcNow).TotalSeconds)),
                label = texts["Someone else's account"],
                // The minutes are for the script.
                text = texts["You see the application as {0}. Minutes left: {1}. Everything you change is recorded.", context.User.Identity?.Name ?? "", "{0}"],
                back = texts["Back to my account"],
            };
            return Results.Text(bar.Replace("/*data*/null", JsonSerializer.Serialize(data)), "text/javascript");
        }).AllowAnonymous();

        // Without an antiforgery token, as it only ends something; but not from another site.
        endpoints.MapPost(options.Path + "/impersonation/end", async (HttpContext context, IImpersonator impersonator) =>
        {
            if (context.Request.Headers["Sec-Fetch-Site"].FirstOrDefault() is { Length: > 0 } site && site is not ("same-origin" or "none"))
                return Results.BadRequest();
            return Results.LocalRedirect(await impersonator.EndAsync() ?? "~/");
        }).AllowAnonymous().DisableAntiforgery();
    }

    private static byte[] ReadBytes(string name)
    {
        using var stream = typeof(AccountExtensions).Assembly.GetManifestResourceStream(name)!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static string Read(string name)
    {
        using var reader = new StreamReader(typeof(AccountExtensions).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    /// <summary>The providers of tokens for links and codes, where the application has not chosen its own.</summary>
    private static void AddTokenProviders(IServiceCollection services, Type user)
    {
        (string Name, Type Type)[] providers =
        [
            (TokenOptions.DefaultProvider, typeof(DataProtectorTokenProvider<>).MakeGenericType(user)),
            (TokenOptions.DefaultAuthenticatorProvider, typeof(AuthenticatorTokenProvider<>).MakeGenericType(user)),
        ];
        foreach (var (_, type) in providers)
            services.TryAddTransient(type);
        services.PostConfigure<IdentityOptions>(o =>
        {
            foreach (var (name, type) in providers)
                o.Tokens.ProviderMap.TryAdd(name, new TokenProviderDescriptor(type));
        });
    }
}
