using CakeOrders.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;

namespace CakeOrders.Web.Identity;

public static class AdminBootstrapper
{
    public static async Task EnsureRolesAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var roleManager =
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        await EnsureRoleAsync(roleManager, AppRoles.Admin);
        await EnsureRoleAsync(roleManager, AppRoles.SuperAdmin);
        await EnsureRoleAsync(roleManager, AppRoles.OrderManager);
        await EnsureRoleAsync(roleManager, AppRoles.User);

        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var configuredOwner = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()
            ["Identity:SuperAdminUsername"]?.Trim();
        if ((await userManager.GetUsersInRoleAsync(AppRoles.SuperAdmin)).Count > 0)
            return;

        ApplicationUser? owner;
        if (string.IsNullOrWhiteSpace(configuredOwner))
        {
            var activeAdmins = (await userManager.GetUsersInRoleAsync(AppRoles.Admin))
                .Where(x => x.IsActive).Take(2).ToList();
            if (activeAdmins.Count != 1)
                return;
            owner = activeAdmins[0];
        }
        else
        {
            owner = await userManager.FindByNameAsync(configuredOwner);
        }

        if (owner is null || !owner.IsActive || !await userManager.IsInRoleAsync(owner, AppRoles.Admin))
            throw new InvalidOperationException("Identity:SuperAdminUsername must match an active existing administrator.");

        if (!await userManager.IsInRoleAsync(owner, AppRoles.SuperAdmin))
        {
            var result = await userManager.AddToRoleAsync(owner, AppRoles.SuperAdmin);
            if (!result.Succeeded)
                throw new InvalidOperationException("Could not assign the SuperAdmin role.");
        }
    }

    public static async Task RunAsync(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager =
            scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        await EnsureRoleAsync(roleManager, AppRoles.Admin);
        await EnsureRoleAsync(roleManager, AppRoles.SuperAdmin);
        await EnsureRoleAsync(roleManager, AppRoles.OrderManager);
        await EnsureRoleAsync(roleManager, AppRoles.User);

        var existingAdmins = await userManager.GetUsersInRoleAsync(AppRoles.Admin);
        if (existingAdmins.Any())
        {
            Console.WriteLine("An administrator already exists. Bootstrap cancelled.");
            return;
        }

        Console.Write("Display name: ");
        var displayName = Console.ReadLine()?.Trim();

        Console.Write("Username: ");
        var username = Console.ReadLine()?.Trim();

        if (string.IsNullOrWhiteSpace(displayName) ||
            string.IsNullOrWhiteSpace(username))
        {
            Console.WriteLine("Display name and username are required.");
            return;
        }

        Console.Write("Password: ");
        var password = ReadHiddenPassword();

        Console.Write("\nConfirm password: ");
        var confirmation = ReadHiddenPassword();

        if (password != confirmation)
        {
            Console.WriteLine("\nPasswords do not match.");
            return;
        }

        var user = new ApplicationUser
        {
            UserName = username,
            DisplayName = displayName,
            IsActive = true,
            EmailConfirmed = true,
            CreatedAtUtc = DateTime.UtcNow
        };

        var createResult = await userManager.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            Console.WriteLine("\nUser creation failed:");
            foreach (var error in createResult.Errors)
                Console.WriteLine($"- {error.Description}");
            return;
        }

        var roleResult = await userManager.AddToRoleAsync(user, AppRoles.Admin);
        if (!roleResult.Succeeded)
        {
            await userManager.DeleteAsync(user);
            Console.WriteLine("\nRole assignment failed. Created user was rolled back.");
            foreach (var error in roleResult.Errors)
                Console.WriteLine($"- {error.Description}");
            return;
        }

        var ownerResult = await userManager.AddToRoleAsync(user, AppRoles.SuperAdmin);
        if (!ownerResult.Succeeded)
        {
            await userManager.DeleteAsync(user);
            throw new InvalidOperationException("Could not assign the initial SuperAdmin role.");
        }

        Console.WriteLine("\nAdministrator created successfully.");
        Console.WriteLine($"Username: {username}");
        Console.WriteLine("The password was not displayed or saved.");
    }

    private static async Task EnsureRoleAsync(
        RoleManager<IdentityRole> roleManager,
        string roleName)
    {
        if (await roleManager.RoleExistsAsync(roleName))
            return;

        var result = await roleManager.CreateAsync(
            new IdentityRole(roleName));

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not create role '{roleName}': " +
                string.Join(", ", result.Errors.Select(x => x.Description)));
        }
    }

    private static string ReadHiddenPassword()
    {
        var password = new System.Text.StringBuilder();

        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
                break;

            if (key.Key == ConsoleKey.Backspace)
            {
                if (password.Length > 0)
                    password.Length--;
                continue;
            }

            if (!char.IsControl(key.KeyChar))
                password.Append(key.KeyChar);
        }

        return password.ToString();
    }
}
