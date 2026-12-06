using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kododo.AuthWay.Demo.Web;

/// <summary>The demo application's own user, with fields of its own that the panel shows.</summary>
public class AppUser : IdentityUser<Guid>
{
    public string? FirstName { get; set; }

    public string? LastName { get; set; }

    public string? Department { get; set; }
}

/// <summary>The demo application's own Identity tables; AuthWay keeps only its own tables, in the authway schema.</summary>
public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, IdentityRole<Guid>, Guid>(options);

/// <summary>Sample users and roles for the public demo.</summary>
public static class DemoData
{
    private static readonly string[] FirstNames =
        ["Anna", "Piotr", "Maria", "Tomasz", "Katarzyna", "Michał", "Agnieszka", "Paweł", "Magdalena", "Jan", "Ewa", "Marek"];

    private static readonly string[] LastNames =
        ["Nowak", "Kowalski", "Wiśniewska", "Wójcik", "Kamińska", "Lewandowski", "Zielińska", "Szymański"];

    private static readonly string[] Departments = ["Finance", "Sales", "IT", "Support", "HR"];

    public static async Task SeedAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // The demo has no migrations of its own: the tables are created once, before AuthWay adds its schema.
        await context.Database.EnsureCreatedAsync();

        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        if (users.Users.Any())
            return;

        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in new[] { "Admin", "Editor", "Viewer" })
            Check(await roles.CreateAsync(new IdentityRole<Guid>(role)));

        var random = new Random(7);
        for (var i = 0; i < 42; i++)
        {
            var first = FirstNames[i % FirstNames.Length];
            var last = LastNames[(i * 5) % LastNames.Length];
            var user = new AppUser
            {
                UserName = Ascii($"{first}.{last}{(i >= FirstNames.Length ? i : "")}"),
                Email = Ascii($"{first}.{last}{i}@example.com"),
                EmailConfirmed = i % 6 != 0,
                FirstName = first,
                LastName = last,
                Department = Departments[i % Departments.Length],
                TwoFactorEnabled = i % 4 == 0,
            };
            Check(await users.CreateAsync(user, "Demo-Passw0rd!"));
            Check(await users.AddToRoleAsync(user, i < 3 ? "Admin" : i % 3 == 0 ? "Editor" : "Viewer"));
            if (i % 11 == 5)
                Check(await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddDays(random.Next(1, 30))));
        }
    }

    /// <summary>Identity's default user names allow only ASCII letters, e.g. no <c>ś</c>.</summary>
    private static string Ascii(string text) =>
        new string(text.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .ToArray())
            .Replace('ł', 'l').Replace('Ł', 'L')
            .ToLowerInvariant();

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Description)));
    }
}
