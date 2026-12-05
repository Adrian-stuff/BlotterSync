using System.Text;
using BlotterSync.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BlotterSync.Operations;

/// <summary>
/// Operator command for the first administrator: <c>dotnet run -- --create-admin &lt;username&gt;</c>.
/// The password is typed at a hidden terminal prompt, never passed as an argument or stored in plain text.
/// In Supabase mode the new account is written to the local database and queued for cloud sync.
/// </summary>
public static class AdminProvisioning
{
    public static bool Requested(string[] args) => args.Length > 0 && args[0] == "--create-admin";

    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]) || args[1].Length is < 3 or > 50)
        {
            Console.Error.WriteLine("Usage: dotnet run -- --create-admin <username (3-50 characters)>");
            return 2;
        }
        var username = args[1].Trim();
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Run this in an interactive terminal so the password can be typed at a hidden prompt.");
            return 2;
        }

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BlotterSyncContext>();
        if (await db.Officers.AnyAsync(o => o.Username == username))
        {
            Console.Error.WriteLine($"An account named {username} already exists. Nothing was changed.");
            return 1;
        }

        var password = Prompt("Password for " + username + ": ");
        if (password.Length is < 8 or > 100)
        {
            Console.Error.WriteLine("The password must be 8 to 100 characters, the same rule as staff registration. Nothing was changed.");
            return 1;
        }
        if (Prompt("Repeat the password: ") != password)
        {
            Console.Error.WriteLine("The passwords do not match. Nothing was changed.");
            return 1;
        }

        var badge = "ADMIN-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        var admin = new Officer
        {
            Username = username, FirstName = "System", LastName = "Administrator", BadgeNumber = badge,
            Role = "Admin", ActiveStatus = true
        };
        admin.PasswordHash = scope.ServiceProvider.GetRequiredService<IPasswordHasher<Officer>>().HashPassword(admin, password);
        db.Officers.Add(admin);
        await db.SaveChangesAsync();
        Console.WriteLine($"Created active administrator {username} (badge {badge}).");
        if (scope.ServiceProvider.GetService<BlotterSync.Sync.CloudSyncService>() is not null)
            Console.WriteLine("It is queued for Supabase and syncs when the BlotterSync server is running and online.");
        return 0;
    }

    private static string Prompt(string label)
    {
        Console.Write(label);
        var value = new StringBuilder();
        for (ConsoleKeyInfo key; (key = Console.ReadKey(intercept: true)).Key != ConsoleKey.Enter;)
        {
            if (key.Key == ConsoleKey.Backspace) { if (value.Length > 0) value.Length--; }
            else if (!char.IsControl(key.KeyChar)) value.Append(key.KeyChar);
        }
        Console.WriteLine();
        return value.ToString();
    }
}
