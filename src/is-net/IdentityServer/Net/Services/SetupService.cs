using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Abstractions.EmailSender;
using IdentityServerNET.Abstractions.SigningCredential;
using IdentityServerNET.Models;
using IdentityServerNET.Services.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IdentityServerNET.Models.Extensions;

namespace IdentityServerNET.Services;

public class SetupService
{
    public SetupService(
            IConfiguration config,
            ISigningCredentialCertificateStorage signingCredentialCertificateStorage,
            IUserDbContext userDb,
            IPasswordHasher<ApplicationUser> passwordHasher,
            IRoleDbContext roleDb = null,
            IClientDbContext clientDb = null,
            IResourceDbContext resourceDb = null,
            ICustomEmailSender mailSender = null,
            DevMigrationService migration = null
        )
    {
        Console.WriteLine("################# Setup ##################");

        LogInstance(signingCredentialCertificateStorage);
        LogInstance(userDb);
        LogInstance(roleDb);
        LogInstance(clientDb);
        LogInstance(resourceDb);
        LogInstance(mailSender);

        // Databases without DefaultAdminLogin does not 
        // support a default admin 
        // => only autocreate user/roles if supported
        if (!String.IsNullOrEmpty(userDb.DefaultAdminLogin))  
        {
            // always try to create all the default roles
            // there my be new ones (eg. Realm) 
            if (roleDb is not null)
            {
                foreach (var methodInfo in typeof(KnownRoles).GetMethods().Where(m => m.ReturnType == typeof(ApplicationRole)))
                {
                    var knownRole = (ApplicationRole)methodInfo.Invoke(Activator.CreateInstance<KnownRoles>(), null);

                    TryCreateRole(roleDb, knownRole).GetAwaiter().GetResult();
                }
            }

            var adminUser = userDb.FindByNameAsync(userDb.DefaultAdminLogin, CancellationToken.None).GetAwaiter().GetResult();

            if (adminUser is null)
            {
                adminUser = new ApplicationUser()
                {
                    UserName = userDb.DefaultAdminLogin,
                    Email = userDb.DefaultAdminLogin.IsValidEmailAddress()
                        ? userDb.DefaultAdminLogin
                        : $"{userDb.DefaultAdminLogin}@identityserver.net",
                    EmailConfirmed = true,
                    Roles =
                        new string[] {
                        KnownRoles.UserAdministrator,
                        KnownRoles.RoleAdministrator,
                        KnownRoles.ResourceAdministrator,
                        KnownRoles.ClientAdministrator,
                        KnownRoles.SigningAdministrator,
                        KnownRoles.SecretsVaultAdministrator,
                        KnownRoles.RealmAdministrator
                        }
                };

                var adminPassword = ResolveAdminPassword(
                    migration?.AdminPassword,
                    config["IdentityServer:Migrations:AdminPassword"],
                    out bool adminPasswordGenerated);

                // A generated password is printed to the log (H6): force a change on first login so
                // the logged value never stays valid. ProfileService/MustChangePasswordMiddleware
                // block everything else until it is changed.
                adminUser.MustChangePassword = adminPasswordGenerated;
                adminUser.PasswordHash = passwordHasher.HashPassword(adminUser, adminPassword);

                var result = userDb.CreateAsync(adminUser, CancellationToken.None).GetAwaiter().GetResult();

                if (result.Succeeded)
                {
                    Console.WriteLine($"User {userDb.DefaultAdminLogin} created");
                    Console.WriteLine($"Password: {adminPassword}");
                    if (adminPasswordGenerated)
                    {
                        Console.WriteLine("(generated one-time password - must be changed at first login)");
                    }
                }
                else
                {
                    Console.WriteLine("Can't create admin user:");
                    Console.WriteLine(result.Errors.FirstOrDefault()?.Description);
                }
            }

        }
        migration?.MigrateAsync().GetAwaiter().GetResult();

        Console.WriteLine("#########################################");
    }

    /// <summary>
    /// Placeholder shipped in the deployment templates (dist/). Treated like "not set" so a template
    /// that was copied unchanged never ends up with a publicly known admin password.
    /// </summary>
    public const string AdminPasswordPlaceholder = "CHANGE-ME";

    /// <summary>
    /// Resolves the initial admin password: the seeding (migration) value, then
    /// <c>IdentityServer:Migrations:AdminPassword</c>. Empty values and the template placeholder
    /// count as not set; then a random password is generated and <paramref name="generated"/> is true.
    /// </summary>
    static public string ResolveAdminPassword(string migrationPassword, string configPassword, out bool generated)
    {
        foreach (var candidate in new[] { migrationPassword, configPassword })
        {
            if (String.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            if (candidate.Trim().Equals(AdminPasswordPlaceholder, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"WARNING: admin password placeholder '{AdminPasswordPlaceholder}' is ignored - generating a random password.");
                continue;
            }

            generated = false;
            return candidate;
        }

        generated = true;
        return PasswordGenerator.GenerateSecurePassword(16);
    }

    async private Task<bool> TryCreateRole(IRoleDbContext roleDb, ApplicationRole role)
    {
        try
        {
            var existingRole = await roleDb.FindByNameAsync(role.Name, CancellationToken.None);
            if(existingRole is not null)
            {
                return true;
            }

            var result = await roleDb.CreateAsync(
                    new ApplicationRole()
                    {
                        Name = role.Name,
                        Description = role.Description,
                    },
                    CancellationToken.None
                );

            return result == IdentityResult.Success;
        }
        catch { return false; }
    }

    private void LogInstance<T>(T instance)
    {
        Console.WriteLine($"{typeof(T).Name}: {(instance is null ? "not registered" : instance.GetType())}");
    }
}
