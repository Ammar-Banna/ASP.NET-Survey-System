using SurveySystem.Web.Features.Admin;

namespace SurveySystem.Web.Infrastructure;

/// <summary>
/// Operational commands, run inside the container:
///   migrate                       apply pending schema migrations and exit
///   admin create &lt;user&gt;           password from ADMIN_PASSWORD env var or stdin
///   admin unlock &lt;user&gt;           clear lockout
///   admin reset-2fa &lt;user&gt;        disable two-factor (lost authenticator)
/// </summary>
public static class Cli
{
    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        await app.Services.GetRequiredService<MigrationRunner>().MigrateAsync();
        if (args[0] == "migrate") { Console.WriteLine("Migrations applied."); return 0; }

        if (args.Length < 3) { Console.Error.WriteLine("usage: admin create|unlock|reset-2fa <user>"); return 2; }
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AdminUserService>();
        var loc = scope.ServiceProvider.GetRequiredService<Localization.Loc>();
        switch (args[1])
        {
            case "create":
                var password = Environment.GetEnvironmentVariable("ADMIN_PASSWORD");
                if (string.IsNullOrEmpty(password)) { Console.Write("Password: "); password = Console.ReadLine(); }
                var error = await users.CreateAsync(args[2], password ?? "");
                if (error is not null) { Console.Error.WriteLine(loc.Get("en", error)); return 1; }
                Console.WriteLine($"Admin '{args[2]}' created.");
                return 0;
            case "unlock":
                await users.AdminResetAsync(args[2], unlock: true, resetTwoFactor: false);
                Console.WriteLine("Unlocked.");
                return 0;
            case "reset-2fa":
                await users.AdminResetAsync(args[2], unlock: true, resetTwoFactor: true);
                Console.WriteLine("Two-factor disabled; the user must re-enrol.");
                return 0;
            default:
                Console.Error.WriteLine("unknown admin command");
                return 2;
        }
    }

    /// <summary>First-run convenience: creates Bootstrap:AdminUserName if there are no admins yet.</summary>
    public static async Task BootstrapAdminAsync(WebApplication app)
    {
        var user = app.Configuration["Bootstrap:AdminUserName"];
        var password = app.Configuration["Bootstrap:AdminPassword"];
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password)) return;
        using var scope = app.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<AdminUserService>();
        if (await users.CountAsync() > 0) return;
        var error = await users.CreateAsync(user, password);
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<WebApplication>>();
        if (error is null) logger.LogInformation("Bootstrap admin created");
        else logger.LogError("Bootstrap admin not created: {Error}", error);
    }
}
