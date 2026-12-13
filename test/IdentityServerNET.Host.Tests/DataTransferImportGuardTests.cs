using IdentityServer.Areas.Admin.Pages.DataTransfer;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Abstractions.Services;
using IdentityServerNET.Models;
using IdentityServerNET.Models.DataTransfer;
using IdentityServerNET.Models.IdentityServerWrappers;
using IdentityServerNET.Models.UserInteraction;
using IdentityServerNET.Services;
using IdentityServerNET.Services.DbContext;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using System.Security.Claims;
using System.Text;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding H3: the DataTransfer import must never grant more than the admin pages would.
/// A realm admin must not be able to import a user holding a global system role (or a role claim),
/// nor a client with another realm's / the system's scopes.
/// </summary>
public class DataTransferImportGuardTests
{
    #region Fakes

    /// <summary>Like the real RealmContext: honors <see cref="RealmScopeOverride"/>.</summary>
    private sealed class FakeRealmContext : IRealmContext
    {
        private readonly RealmModel? _realm;
        private readonly FakeRealmDb? _realmDb;
        public FakeRealmContext(RealmModel? realm, FakeRealmDb? realmDb = null) { _realm = realm; _realmDb = realmDb; }

        public async Task<RealmModel?> GetCurrentRealmAsync(CancellationToken ct = default)
        {
            if (RealmScopeOverride.IsActive)
            {
                return RealmScopeOverride.Current is null || _realmDb is null
                    ? null
                    : await _realmDb.FindByNameAsync(RealmScopeOverride.Current, ct);
            }
            return _realm;
        }

        public Task<string?> GetCurrentRealmNameAsync(CancellationToken ct = default)
            => Task.FromResult(RealmScopeOverride.IsActive ? RealmScopeOverride.Current : _realm?.Name);
    }

    private sealed class FakeRealmDb : IRealmDbContext
    {
        public readonly List<RealmModel> Realms = new();
        public Task<RealmModel?> FindByNameAsync(string realmName, CancellationToken ct) => Task.FromResult(Realms.FirstOrDefault(r => r.Name == realmName));
        public Task<RealmModel?> FindByDomainAsync(string domain, CancellationToken ct) => Task.FromResult(Realms.FirstOrDefault(r => r.Domains.Contains(domain, StringComparer.OrdinalIgnoreCase)));
        public Task<IEnumerable<RealmModel>> GetAllAsync(CancellationToken ct) => Task.FromResult<IEnumerable<RealmModel>>(Realms.ToArray());
        public Task CreateAsync(RealmModel realm, CancellationToken ct) => Task.CompletedTask;
        public Task UpdateAsync(RealmModel realm, CancellationToken ct) => Task.CompletedTask;
        public Task DeleteAsync(RealmModel realm, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeAdminUserDb : IAdminUserDbContext
    {
        public readonly List<ApplicationUser> Users = new();
        public string DefaultAdminLogin => "";
        public UserDbContextConfiguration ContextConfiguration => new();
        public Task<IEnumerable<ApplicationUser>> GetUsersAsync(int limit, int skip, CancellationToken ct) => Task.FromResult<IEnumerable<ApplicationUser>>(Users.Skip(skip).Take(limit).ToArray());
        public Task<IEnumerable<ApplicationUser>> FindUsers(string term, CancellationToken ct) => Task.FromResult<IEnumerable<ApplicationUser>>(Users.ToArray());
        public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken ct) { Users.Add(user); return Task.FromResult(IdentityResult.Success); }
        public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(IdentityResult.Success);
        public Task<ApplicationUser?> FindByIdAsync(string id, CancellationToken ct) => Task.FromResult(Users.FirstOrDefault(u => u.Id == id));
        public Task<ApplicationUser?> FindByNameAsync(string name, CancellationToken ct) => Task.FromResult(Users.FirstOrDefault(u => string.Equals(u.UserName, name, StringComparison.OrdinalIgnoreCase)));
        public Task<ApplicationUser?> FindByEmailAsync(string email, CancellationToken ct) => Task.FromResult(Users.FirstOrDefault(u => string.Equals(u.Email, email, StringComparison.OrdinalIgnoreCase)));
        public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken ct) => Task.FromResult(IdentityResult.Success);
        public Task<T> UpdatePropertyAsync<T>(ApplicationUser user, string prop, T val, CancellationToken ct) => Task.FromResult(val);
        public Task UpdatePropertyByEditorInfoAsync(ApplicationUser user, EditorInfo info, object val, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeRoleDb : IRoleDbContext, IAdminRoleDbContext
    {
        public readonly List<ApplicationRole> Store = new();
        public Task<IdentityResult> CreateAsync(ApplicationRole role, CancellationToken ct) { Store.Add(role); return Task.FromResult(IdentityResult.Success); }
        public Task<IdentityResult> DeleteAsync(ApplicationRole role, CancellationToken ct) => Task.FromResult(IdentityResult.Success);
        public Task<ApplicationRole?> FindByIdAsync(string roleId, CancellationToken ct) => Task.FromResult(Store.FirstOrDefault(r => r.Id == roleId));
        public Task<ApplicationRole?> FindByNameAsync(string name, CancellationToken ct) => Task.FromResult(Store.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)));
        public Task<IdentityResult> UpdateAsync(ApplicationRole role, CancellationToken ct) => Task.FromResult(IdentityResult.Success);
        public Task<T> UpdatePropertyAsync<T>(ApplicationRole role, string prop, T val, CancellationToken ct) => Task.FromResult(val);
        public Task<IEnumerable<ApplicationRole>> GetRolesAsync(int limit, int skip, CancellationToken ct) => Task.FromResult<IEnumerable<ApplicationRole>>(Store.Skip(skip).Take(limit).ToArray());
        public Task<IEnumerable<ApplicationRole>> FindRoles(string term, CancellationToken ct) => Task.FromResult<IEnumerable<ApplicationRole>>(Store.ToArray());

        public void Seed(params string[] names)
        {
            foreach (var n in names) Store.Add(new ApplicationRole { Id = n, Name = n, NormalizedName = n.ToUpperInvariant() });
        }
    }

    private sealed class FakeClientDb : IClientDbContext, IClientDbContextModify
    {
        public readonly List<ClientModel> Store = new();
        public Task<ClientModel?> FindClientByIdAsync(string clientId) => Task.FromResult(Store.FirstOrDefault(c => c.ClientId == clientId));
        public Task AddClientAsync(ClientModel client) { Store.Add(client); return Task.CompletedTask; }
        public Task UpdateClientAsync(ClientModel client, IEnumerable<string>? propertyNames = null) => Task.CompletedTask;
        public Task RemoveClientAsync(ClientModel client) => Task.CompletedTask;
        public Task<IEnumerable<ClientModel>> GetAllClients() => Task.FromResult<IEnumerable<ClientModel>>(Store.ToArray());
    }

    private sealed class FakeResourceDb : IResourceDbContext, IResourceDbContextModify
    {
        public readonly Dictionary<string, ApiResourceModel> Apis = new();
        public readonly Dictionary<string, IdentityResourceModel> Identities = new();
        public Task<ApiResourceModel?> FindApiResourceAsync(string name) => Task.FromResult(Apis.TryGetValue(name, out var r) ? r : null);
        public Task<IEnumerable<ApiResourceModel>> FindApiResourcesByScopeAsync(IEnumerable<string> scopeNames) => Task.FromResult<IEnumerable<ApiResourceModel>>(Apis.Values.ToArray());
        public Task<IEnumerable<ApiResourceModel>> GetAllApiResources() => Task.FromResult<IEnumerable<ApiResourceModel>>(Apis.Values.ToArray());
        public Task<IdentityResourceModel?> FindIdentityResource(string name) => Task.FromResult(Identities.TryGetValue(name, out var r) ? r : null);
        public Task<IEnumerable<IdentityResourceModel>> GetAllIdentityResources() => Task.FromResult<IEnumerable<IdentityResourceModel>>(Identities.Values.ToArray());
        public Task AddApiResourceAsync(ApiResourceModel r) { Apis[r.Name] = r; return Task.CompletedTask; }
        public Task UpdateApiResourceAsync(ApiResourceModel r, IEnumerable<string>? p = null) => Task.CompletedTask;
        public Task RemoveApiResourceAsync(ApiResourceModel r) => Task.CompletedTask;
        public Task AddIdentityResourceAsync(IdentityResourceModel r) { Identities[r.Name] = r; return Task.CompletedTask; }
        public Task UpdateIdentityResourceAsync(IdentityResourceModel r, IEnumerable<string>? p = null) => Task.CompletedTask;
        public Task RemoveIdentityResourceAsync(IdentityResourceModel r) => Task.CompletedTask;

        public void SeedApi(string name, params string[] scopes)
            => Apis[name] = new ApiResourceModel { Name = name, Scopes = scopes.Select(s => new ScopeModel { Name = s }).ToList() };
        public void SeedIdentity(string name) => Identities[name] = new IdentityResourceModel { Name = name };
    }

    /// <summary>Grants exactly the given policy names.</summary>
    private sealed class FakeAuthorizationService : IAuthorizationService
    {
        private readonly HashSet<string> _granted;
        public FakeAuthorizationService(IEnumerable<string> granted) => _granted = new(granted);

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
            => Task.FromResult(AuthorizationResult.Failed());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
            => Task.FromResult(_granted.Contains(policyName) ? AuthorizationResult.Success() : AuthorizationResult.Failed());
    }

    private static readonly string[] AllPolicies =
    {
        DataTransferSections.UserPolicy, DataTransferSections.RolePolicy,
        DataTransferSections.ClientPolicy, DataTransferSections.ResourcePolicy,
    };

    private sealed class NullTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class Env
    {
        public readonly FakeRealmDb RealmDb = new();
        public readonly FakeAdminUserDb UserDb = new();
        public readonly FakeRoleDb RoleBackend = new();
        public readonly FakeClientDb ClientBackend = new();
        public readonly FakeResourceDb ResourceBackend = new();

        public Env()
        {
            RealmDb.Realms.Add(new RealmModel { Name = "xyz", PrimaryDomain = "xyz.com", Domains = new List<string> { "xyz.com" } });
            RealmDb.Realms.Add(new RealmModel { Name = "acme", PrimaryDomain = "acme.com", Domains = new List<string> { "acme.com" } });

            RoleBackend.Seed(
                "realm-administrator", "signing-administrator", "user-administrator", "role-administrator",
                "user-administrator@xyz", "client-administrator@xyz",
                "user-administrator@acme");

            ResourceBackend.SeedIdentity("openid");
            ResourceBackend.SeedIdentity("profile");
            ResourceBackend.SeedIdentity("custom-claims@xyz");
            ResourceBackend.SeedIdentity("custom-claims@acme");
            ResourceBackend.SeedApi("secrets-vault", "secrets-vault", "secrets-vault.locker@xyz", "secrets-vault.locker@acme", "secrets-vault.global-locker");
            ResourceBackend.SeedApi("signing-api", "signing-api");
            ResourceBackend.SeedApi("orders@xyz", "orders@xyz", "orders@xyz.read");
            ResourceBackend.SeedApi("billing@acme", "billing@acme");
        }

        /// <param name="realm">null = system admin.</param>
        /// <param name="policies">granted admin policies; null = all four.</param>
        public IndexModel Page(string? realm, IEnumerable<string>? policies = null, Dictionary<string, string?>? extraConfig = null, bool withAuthorization = true)
        {
            var current = realm is null ? null : RealmDb.Realms.Single(r => r.Name == realm);
            var realmContext = new FakeRealmContext(current, RealmDb);
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["identityserver:Admin:AllowDataTransfer"] = "true" })
                .AddInMemoryCollection(extraConfig ?? new())
                .Build();

            var page = new IndexModel(
                config,
                UserDb,
                new RealmScopedRoleDbContext(RoleBackend, realmContext),
                new RealmScopedClientDbContext(ClientBackend, realmContext),
                new RealmScopedResourceDbContext(ResourceBackend, realmContext),
                realmContext,
                new RealmUserScope(realmContext, RealmDb),
                withAuthorization ? new FakeAuthorizationService(policies ?? AllPolicies) : null);
            var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", "admin") }, "test")) };
            page.PageContext = new PageContext { HttpContext = httpContext };
            page.TempData = new TempDataDictionary(httpContext, new NullTempDataProvider());
            return page;
        }
    }

    private static IFormFile JsonFile(IdentityServerExportModel export)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(export));
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "ImportFile", "import.json");
    }

    private static IFormFile CsvFile(string csv)
    {
        var bytes = Encoding.UTF8.GetBytes(csv);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "ImportCsvFile", "import.csv");
    }

    private static ImportSummary Summary(IndexModel page)
        => JsonConvert.DeserializeObject<ImportSummary>((string)page.TempData["ImportSummaryJson"]!)!;

    private static ApplicationUser NewUser(string email, params string[] roles) => new()
    {
        Id = Guid.NewGuid().ToString(),
        UserName = email,
        NormalizedUserName = email.ToUpperInvariant(),
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        PasswordHash = "hash",
        Roles = roles.Length > 0 ? roles.ToList() : null,
    };

    #endregion

    #region Guard (unit)

    [Fact]
    public void FilterUserRoles_RemovesRolesNotInAllowedSet()
    {
        var user = NewUser("alice@xyz.com", "realm-administrator", "user-administrator@xyz", "user-administrator@acme", "", "user-administrator@xyz");
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "user-administrator@xyz", "client-administrator@xyz" };

        var removed = DataTransferImportGuard.FilterUserRoles(user, allowed);

        Assert.Equal(new[] { "user-administrator@xyz" }, user.Roles);
        Assert.Equal(new[] { "realm-administrator", "user-administrator@acme", "" }, removed);
    }

    [Fact]
    public void FilterUserRoles_IsCaseSensitive_LikeTheRoleCheck()
    {
        var user = NewUser("alice@xyz.com", "User-Administrator@xyz");
        var removed = DataTransferImportGuard.FilterUserRoles(user, new HashSet<string>(StringComparer.Ordinal) { "user-administrator@xyz" });

        Assert.Null(user.Roles);
        Assert.Single(removed);
    }

    [Fact]
    public void RemoveRoleClaims_DropsJwtAndMicrosoftRoleClaims_KeepsOthers()
    {
        var user = NewUser("alice@xyz.com");
        user.Claims = new List<Claim>
        {
            new("given_name", "Alice"),
            new("role", "realm-administrator"),
            new(ClaimTypes.Role, "signing-administrator"),
        };

        var removed = DataTransferImportGuard.RemoveRoleClaims(user);

        Assert.Equal(new[] { "realm-administrator", "signing-administrator" }, removed);
        Assert.Equal(new[] { "given_name" }, user.Claims.Select(c => c.Type));
    }

    [Fact]
    public void AssignableClientScopes_RealmAdmin_OwnRealmPlusGlobalIdentityPlusSharedVault()
    {
        var env = new Env();
        var scopes = DataTransferImportGuard.GetAssignableClientScopes(
            "xyz", env.ResourceBackend.Apis.Values, env.ResourceBackend.Identities.Values);

        Assert.Equal(
            new[] { "custom-claims@xyz", "openid", "orders@xyz", "orders@xyz.read", "profile", "secrets-vault", "secrets-vault.locker@xyz" },
            scopes.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void AssignableClientScopes_GlobalClient_OnlyGlobalScopes()
    {
        var env = new Env();
        var scopes = DataTransferImportGuard.GetAssignableClientScopes(
            null, env.ResourceBackend.Apis.Values, env.ResourceBackend.Identities.Values);

        Assert.Equal(
            new[] { "openid", "profile", "secrets-vault", "secrets-vault.global-locker", "signing-api" },
            scopes.OrderBy(s => s, StringComparer.Ordinal));
    }

    [Fact]
    public void FilterApiResourceScopes_RealmAdmin_DropsForeignRealmAndForeignVaultScopes()
    {
        var api = new ApiResourceModel
        {
            Name = "my-api",
            Scopes = new[] { "my-api", "my-api.read", "my-api@xyz.write", "steal@acme", "secrets-vault.global-locker", "secrets-vault.locker@acme", "secrets-vault.locker@xyz" }
                .Select(s => new ScopeModel { Name = s }).ToList()
        };

        var removed = DataTransferImportGuard.FilterApiResourceScopes(api, "xyz");

        Assert.Equal(new[] { "my-api", "my-api.read", "my-api@xyz.write", "secrets-vault.locker@xyz" }, api.Scopes!.Select(s => s.Name));
        Assert.Equal(new[] { "steal@acme", "secrets-vault.global-locker", "secrets-vault.locker@acme" }, removed);
    }

    [Fact]
    public void FilterApiResourceScopes_SystemAdmin_Unrestricted()
    {
        var api = new ApiResourceModel { Name = "a", Scopes = new List<ScopeModel> { new() { Name = "x@acme" } } };
        Assert.Empty(DataTransferImportGuard.FilterApiResourceScopes(api, null));
        Assert.Single(api.Scopes!);
    }

    #endregion

    #region Import page (end-to-end with the real realm decorators)

    [Fact]
    public async Task JsonImport_RealmAdmin_CannotImportUserWithGlobalOrForeignRoles()
    {
        var env = new Env();
        var page = env.Page("xyz");

        var attacker = NewUser("mallory@xyz.com",
            "realm-administrator", "signing-administrator", "user-administrator", // global system roles
            "user-administrator@acme",                                           // other realm
            "user-administrator@xyz", "app-user@xyz",                            // own realm (app-user imported below)
            "does-not-exist@xyz");
        attacker.Claims = new List<Claim> { new("role", "realm-administrator"), new("given_name", "Mallory") };

        page.ImportFile = JsonFile(new IdentityServerExportModel
        {
            Roles = new[] { new ApplicationRole { Name = "app-user@xyz", NormalizedName = "APP-USER@XYZ" } },
            Users = new[] { attacker },
        });

        await page.OnPostImportAsync();

        var stored = env.UserDb.Users.Single(u => u.UserName == "mallory@xyz.com");
        Assert.Equal(new[] { "user-administrator@xyz", "app-user@xyz" }, stored.Roles);
        Assert.DoesNotContain(stored.Claims, c => c.Type == "role");
        Assert.Contains(stored.Claims, c => c.Type == "given_name");

        var summary = Summary(page);
        Assert.Equal(1, summary.UsersImported);
        Assert.Equal(6, summary.Rejected.Count); // 5 roles + 1 role claim
        Assert.Contains(summary.Rejected, r => r.Contains("'realm-administrator'") && r.Contains("role '"));
        Assert.Contains(summary.Rejected, r => r.Contains("role claim 'realm-administrator'"));
    }

    [Fact]
    public async Task JsonImport_SystemAdmin_GlobalUserKeepsGlobalRoles_RealmUserGetsOnlyRealmRoles()
    {
        var env = new Env();
        var page = env.Page(null);

        page.ImportFile = JsonFile(new IdentityServerExportModel
        {
            Users = new[]
            {
                NewUser("root@global.example", "realm-administrator", "user-administrator@xyz"),
                NewUser("bob@xyz.com", "realm-administrator", "user-administrator@xyz"),
            },
        });

        await page.OnPostImportAsync();

        Assert.Equal(new[] { "realm-administrator" }, env.UserDb.Users.Single(u => u.UserName == "root@global.example").Roles);
        Assert.Equal(new[] { "user-administrator@xyz" }, env.UserDb.Users.Single(u => u.UserName == "bob@xyz.com").Roles);
        Assert.Equal(2, Summary(page).Rejected.Count);
    }

    [Fact]
    public async Task JsonImport_RealmAdmin_ClientScopesLimitedToOwnRealm_ResourcesImportedFirst()
    {
        var env = new Env();
        var page = env.Page("xyz");

        page.ImportFile = JsonFile(new IdentityServerExportModel
        {
            Clients = new[]
            {
                new ClientModel
                {
                    ClientId = "app@xyz",
                    AllowedScopes = new List<string>
                    {
                        "openid", "profile", "offline_access",
                        "orders@xyz.read", "new-api@xyz",
                        "secrets-vault", "secrets-vault.locker@xyz",
                        "secrets-vault.locker@acme", "secrets-vault.global-locker",
                        "billing@acme", "signing-api", "custom-claims@acme",
                    }
                }
            },
            // Declared after the client in the file, but must still be assignable: resources are imported first.
            ApiResources = new[] { new ApiResourceModel { Name = "new-api@xyz", Scopes = new List<ScopeModel> { new() { Name = "new-api@xyz" } } } },
        });

        await page.OnPostImportAsync();

        var client = env.ClientBackend.Store.Single(c => c.ClientId == "app@xyz");
        Assert.Equal(
            new[] { "openid", "profile", "offline_access", "orders@xyz.read", "new-api@xyz", "secrets-vault", "secrets-vault.locker@xyz" },
            client.AllowedScopes);
        Assert.Equal(5, Summary(page).Rejected.Count);
    }

    [Fact]
    public async Task JsonImport_RealmAdmin_ApiResourceWithForeignScopes_ScopesStripped()
    {
        var env = new Env();
        var page = env.Page("xyz");

        page.ImportFile = JsonFile(new IdentityServerExportModel
        {
            ApiResources = new[]
            {
                new ApiResourceModel
                {
                    Name = "evil",
                    Scopes = new List<ScopeModel> { new() { Name = "evil" }, new() { Name = "secrets-vault.locker@acme" } }
                }
            },
        });

        await page.OnPostImportAsync();

        var api = env.ResourceBackend.Apis["evil@xyz"];
        Assert.Equal(new[] { "evil" }, api.Scopes!.Select(s => s.Name));
        Assert.Single(Summary(page).Rejected);
    }

    [Fact]
    public async Task CsvImport_RealmAdmin_GlobalRolesStripped()
    {
        var env = new Env();
        var page = env.Page("xyz");

        page.ImportCsvFile = CsvFile(
            "Email;PasswordHash;Roles\n" +
            "eve@xyz.com;hash;\"realm-administrator,user-administrator@xyz,user-administrator@acme\"\n");

        await page.OnPostImportCsvAsync();

        Assert.Equal(new[] { "user-administrator@xyz" }, env.UserDb.Users.Single(u => u.Email == "eve@xyz.com").Roles);
        Assert.Equal(2, Summary(page).Rejected.Count);
    }

    #endregion

    #region Area policies (H3 part 2)

    private static IdentityServerExportModel ReadExport(IActionResult result)
    {
        var file = Assert.IsType<FileContentResult>(result);
        return JsonConvert.DeserializeObject<IdentityServerExportModel>(Encoding.UTF8.GetString(file.FileContents))!;
    }

    private static void SeedExportData(Env env)
    {
        env.UserDb.Users.Add(NewUser("alice@xyz.com", "user-administrator@xyz"));
        env.ClientBackend.Store.Add(new ClientModel { ClientId = "app@xyz" });
    }

    [Fact]
    public async Task Export_OnlyClientAdministrator_ExportsOnlyClients()
    {
        var env = new Env();
        SeedExportData(env);
        var page = env.Page("xyz", new[] { DataTransferSections.ClientPolicy });

        var export = ReadExport(await page.OnGetExportAsync());

        Assert.Empty(export.Users);
        Assert.Empty(export.Roles);
        Assert.Empty(export.ApiResources);
        Assert.Empty(export.IdentityResources);
        Assert.Equal(new[] { "app@xyz" }, export.Clients.Select(c => c.ClientId));
    }

    [Fact]
    public async Task Export_DenyAdminUsersConfig_SkipsUsersEvenWithPolicy()
    {
        var env = new Env();
        SeedExportData(env);
        var page = env.Page("xyz", extraConfig: new() { ["identityserver:admin:DenyAdminUsers"] = "true" });

        var export = ReadExport(await page.OnGetExportAsync());

        Assert.Empty(export.Users);
        Assert.NotEmpty(export.Clients);
    }

    [Fact]
    public async Task Export_NoAuthorizationService_FailsClosed()
    {
        var env = new Env();
        SeedExportData(env);
        var page = env.Page(null, withAuthorization: false);

        var export = ReadExport(await page.OnGetExportAsync());

        Assert.Empty(export.Users);
        Assert.Empty(export.Clients);
    }

    [Fact]
    public async Task Import_OnlyClientAdministrator_UsersRolesResourcesSkippedAndReported()
    {
        var env = new Env();
        var page = env.Page("xyz", new[] { DataTransferSections.ClientPolicy });

        page.ImportFile = JsonFile(new IdentityServerExportModel
        {
            Roles = new[] { new ApplicationRole { Name = "x@xyz" } },
            Users = new[] { NewUser("mallory@xyz.com", "user-administrator@xyz") },
            ApiResources = new[] { new ApiResourceModel { Name = "api@xyz" } },
            Clients = new[] { new ClientModel { ClientId = "app@xyz" } },
        });

        await page.OnPostImportAsync();

        Assert.Empty(env.UserDb.Users);
        Assert.DoesNotContain(env.RoleBackend.Store, r => r.Name == "x@xyz");
        Assert.False(env.ResourceBackend.Apis.ContainsKey("api@xyz"));
        Assert.Contains(env.ClientBackend.Store, c => c.ClientId == "app@xyz");

        var summary = Summary(page);
        Assert.Equal(3, summary.SkippedSections.Count);
        Assert.Contains(summary.SkippedSections, s => s.StartsWith("Users:") && s.Contains("user-administrator"));
    }

    [Fact]
    public async Task Import_UserAdministratorWithoutRoleAdministrator_UserImportedWithoutRoles()
    {
        var env = new Env();
        var page = env.Page("xyz", new[] { DataTransferSections.UserPolicy });

        page.ImportFile = JsonFile(new IdentityServerExportModel
        {
            Users = new[] { NewUser("bob@xyz.com", "user-administrator@xyz", "client-administrator@xyz") },
        });

        await page.OnPostImportAsync();

        Assert.Null(env.UserDb.Users.Single().Roles);
        Assert.Equal(2, Summary(page).Rejected.Count(r => r.Contains("role-administrator required")));
    }

    [Fact]
    public async Task CsvImport_WithoutUserAdministrator_ImportsNothing()
    {
        var env = new Env();
        var page = env.Page("xyz", new[] { DataTransferSections.ClientPolicy });
        page.ImportCsvFile = CsvFile("Email;PasswordHash\neve@xyz.com;hash\n");

        await page.OnPostImportCsvAsync();

        Assert.Empty(env.UserDb.Users);
        Assert.StartsWith("Error:", page.StatusMessage);
    }

    #endregion

    #region Sensitive user data (H3 part 2)

    private static ApplicationUser UserWithSecrets(string email)
    {
        var u = NewUser(email);
        u.SecurityStamp = "STAMP";
        u.AuthenticatorKey = "AUTHKEY";
        u.TfaRecoveryCodes = new[] { "rc1", "rc2" };
        u.TwoFactorEnabled = true;
        u.AccessFailedCount = 3;
        u.LockoutEnabled = true;
        u.LockoutEnd = DateTimeOffset.UtcNow.AddDays(1);
        u.IsLocked = true;
        return u;
    }

    [Fact]
    public async Task Export_Default_OmitsCredentials_KeepsLockState_StoreUntouched()
    {
        var env = new Env();
        var stored = UserWithSecrets("alice@global.example");
        env.UserDb.Users.Add(stored);
        var page = env.Page(null);

        var exported = ReadExport(await page.OnGetExportAsync()).Users.Single();

        Assert.Null(exported.PasswordHash);
        Assert.Null(exported.SecurityStamp);
        Assert.True(string.IsNullOrEmpty(exported.AuthenticatorKey));
        Assert.True(exported.TfaRecoveryCodes is null || !exported.TfaRecoveryCodes.Any());
        Assert.False(exported.TwoFactorEnabled);
        Assert.Equal(0, exported.AccessFailedCount);
        // lock state is kept, otherwise a re-import would unlock the account
        Assert.True(exported.IsLocked);
        Assert.True(exported.LockoutEnabled);
        Assert.NotNull(exported.LockoutEnd);

        // the store's own instance must not have been modified
        Assert.Equal("hash", stored.PasswordHash);
        Assert.Equal("AUTHKEY", stored.AuthenticatorKey);
    }

    [Fact]
    public async Task Export_IncludeSensitive_SystemAdmin_ContainsCredentials()
    {
        var env = new Env();
        env.UserDb.Users.Add(UserWithSecrets("alice@global.example"));
        var page = env.Page(null);

        var exported = ReadExport(await page.OnGetExportAsync(includeSensitive: true)).Users.Single();

        Assert.Equal("hash", exported.PasswordHash);
        Assert.Equal("STAMP", exported.SecurityStamp);
        Assert.Equal("AUTHKEY", exported.AuthenticatorKey);
        Assert.Equal(new[] { "rc1", "rc2" }, exported.TfaRecoveryCodes);
    }

    [Fact]
    public async Task Export_IncludeSensitive_RealmAdmin_Forbidden()
    {
        var env = new Env();
        env.UserDb.Users.Add(UserWithSecrets("alice@xyz.com"));
        var page = env.Page("xyz");

        Assert.IsType<ForbidResult>(await page.OnGetExportAsync(includeSensitive: true));
    }

    [Fact]
    public async Task Import_RealmAdmin_NewSecurityStamp_No2fa()
    {
        var env = new Env();
        var page = env.Page("xyz");
        page.ImportFile = JsonFile(new IdentityServerExportModel { Users = new[] { UserWithSecrets("alice@xyz.com") } });

        await page.OnPostImportAsync();

        var user = env.UserDb.Users.Single();
        Assert.False(string.IsNullOrEmpty(user.SecurityStamp));
        Assert.NotEqual("STAMP", user.SecurityStamp);
        Assert.True(string.IsNullOrEmpty(user.AuthenticatorKey));
        Assert.Null(user.TfaRecoveryCodes);
        Assert.False(user.TwoFactorEnabled);
        Assert.Equal("hash", user.PasswordHash);
        Assert.Contains(Summary(page).Rejected, r => r.Contains("2FA"));
    }

    [Fact]
    public async Task Import_SystemAdmin_NewSecurityStamp_Keeps2fa()
    {
        var env = new Env();
        var page = env.Page(null);
        page.ImportFile = JsonFile(new IdentityServerExportModel { Users = new[] { UserWithSecrets("alice@global.example") } });

        await page.OnPostImportAsync();

        var user = env.UserDb.Users.Single();
        Assert.NotEqual("STAMP", user.SecurityStamp);
        Assert.Equal("AUTHKEY", user.AuthenticatorKey);
        Assert.Equal(new[] { "rc1", "rc2" }, user.TfaRecoveryCodes);
        Assert.True(user.TwoFactorEnabled);
    }

    #endregion
}
