using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ProBookz.Domain.Entities;
using ProBookz.Infrastructure;

namespace ProBookz.Api.Auth;

/// <summary>Creates (or promotes) the ProBookz super admin. The password comes from the PROBOOKZ_ADMIN_PASSWORD environment variable, never the command line.</summary>
public static class SuperAdminSetup
{
    public static async Task RunAsync(IServiceProvider services, string? email, string? name)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --create-super-admin you@company.com \"Your Name\"  (password in PROBOOKZ_ADMIN_PASSWORD)");
            return;
        }
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        email = email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user == null)
        {
            var password = Environment.GetEnvironmentVariable("PROBOOKZ_ADMIN_PASSWORD");
            if (string.IsNullOrEmpty(password) || password.Length < 12)
            {
                Console.Error.WriteLine("Set PROBOOKZ_ADMIN_PASSWORD (at least 12 characters) before running this.");
                return;
            }
            user = new User { Email = email, Name = string.IsNullOrWhiteSpace(name) ? "ProBookz Admin" : name.Trim() };
            user.PasswordHash = new PasswordHasher<User>().HashPassword(user, password);
            db.Users.Add(user);
        }
        user.IsSuperAdmin = true;
        await db.SaveChangesAsync();
        Console.WriteLine($"Super admin ready: {email}");
    }
}
