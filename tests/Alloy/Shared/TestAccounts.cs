using DavidHome.Optimizely.JobLogger.Plugin;
using EPiServer.Cms.UI.AspNetIdentity;
using EPiServer.Security;
using Microsoft.AspNetCore.Identity;

namespace Alloy;

internal static class TestAccounts
{
    public static async Task CreateAsync(IServiceProvider services)
    {
        var users = services.GetRequiredService<ApplicationUserManager<ApplicationUser>>();
        var roles = services.GetRequiredService<RoleManager<IdentityRole>>();
        var password = Environment.GetEnvironmentVariable("JOBLOGGER_PASSWORD")
            ?? throw new InvalidOperationException("The runner must supply the per-run account password.");
        const string readers = "JobLogReaders";
        foreach (var role in new[] { "WebAdmins", "WebEditors", readers })
        {
            if (!await roles.RoleExistsAsync(role))
            {
                Check(await roles.CreateAsync(new IdentityRole(role)));
            }
        }

        foreach (var (name, membership) in new[]
        {
            ("alloy.admin@example.test", new[] { "WebAdmins", "WebEditors", readers }),
            ("alloy.editor@example.test", new[] { "WebEditors" })
        })
        {
            var user = new ApplicationUser { UserName = name, Email = name, EmailConfirmed = true, IsApproved = true };
            Check(await users.CreateAsync(user, password));
            Check(await users.AddToRolesAsync(user, membership));
        }

        var viewLogs = JobLogPermissions.ViewLogs;
        if (!services.GetRequiredService<PermissionTypeRepository>().List().Contains(viewLogs))
        {
            throw new InvalidOperationException("JobLogger did not register its ViewLogs permission.");
        }

        await services.GetRequiredService<PermissionRepository>()
            .SavePermissionsAsync(viewLogs, [new SecurityEntity(readers, SecurityEntityType.Role)]);
    }

    private static void Check(IdentityResult result)
    {
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(string.Join(", ", result.Errors.Select(error => error.Description)));
        }
    }
}
