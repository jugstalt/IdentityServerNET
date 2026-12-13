#nullable enable

using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Abstractions.Services;
using IdentityServerNET.Extensions;
using IdentityServerNET.Models;
using IdentityServerNET.Models.DataTransfer;
using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Models.IdentityServerWrappers;
using IdentityServerNET.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Admin.Pages.DataTransfer;

public class IndexModel : SecurePageModel
{
    private readonly IConfiguration _configuration;
    private readonly IAdminUserDbContext? _userDb;
    private readonly IAdminRoleDbContext? _roleDb;
    private readonly IClientDbContextModify? _clientDb;
    private readonly IResourceDbContextModify? _resourceDb;
    private readonly IRealmContext? _realmContext;
    private readonly IRealmUserScope? _realmUserScope;
    private readonly IAuthorizationService? _authorizationService;

    public IndexModel(
        IConfiguration configuration,
        IUserDbContext? userDb = null,
        IRoleDbContext? roleDb = null,
        IClientDbContext? clientDb = null,
        IResourceDbContext? resourceDb = null,
        IRealmContext? realmContext = null,
        IRealmUserScope? realmUserScope = null,
        IAuthorizationService? authorizationService = null)
    {
        _configuration = configuration;
        _userDb = userDb as IAdminUserDbContext;
        _roleDb = roleDb as IAdminRoleDbContext;
        _clientDb = clientDb as IClientDbContextModify;
        _resourceDb = resourceDb as IResourceDbContextModify;
        _realmContext = realmContext;
        _realmUserScope = realmUserScope;
        _authorizationService = authorizationService;
    }

    [BindProperty]
    public IFormFile? ImportFile { get; set; }

    [BindProperty]
    public IFormFile? ImportCsvFile { get; set; }

    public ImportSummary? LastImport { get; set; }

    /// <summary>Current realm name, or null for the system admin (global namespace).</summary>
    public string? CurrentRealm { get; private set; }

    /// <summary>The areas the caller may export/import (each needs its own admin policy).</summary>
    public DataTransferSections Sections { get; private set; } = DataTransferSections.None;

    /// <summary>System admin (no realm): the only caller that may export/import sensitive user data.</summary>
    public bool IsSystemAdmin { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!_configuration.AllowDataTransfer())
            return NotFound();

        var (realmName, _) = await GetCurrentRealmInfoAsync();
        IsSystemAdmin = realmName is null;
        Sections = await GetAllowedSectionsAsync();

        return Page();
    }

    /// <param name="includeSensitive">
    /// Include password hashes, security stamps, 2FA keys/recovery codes and the failed-login counter.
    /// System admin only.
    /// </param>
    public async Task<IActionResult> OnGetExportAsync(bool includeSensitive = false)
    {
        if (!_configuration.AllowDataTransfer())
            return NotFound();

        var (realmName, realmDomains) = await GetCurrentRealmInfoAsync();
        var sections = await GetAllowedSectionsAsync();

        if (includeSensitive && realmName is not null)
            return Forbid();

        var export = new IdentityServerExportModel
        {
            ExportedAt = DateTime.UtcNow.ToString("O"),
            SourceOrigin = _configuration["IdentityServer:PublicOrigin"] ?? ""
        };

        if (_userDb != null && sections.Users)
        {
            var allUsers = await LoadAllUsersAsync();
            var users = realmName is null
                ? allUsers
                : allUsers.Where(u => UserDomainInRealm(u, realmDomains)).ToList();

            // Never mutate the store's own instances (in-memory stores hand them out directly).
            export.Users = users
                .Select(DataTransferImportGuard.CloneUser)
                .Select(u => { if (!includeSensitive) DataTransferImportGuard.StripSensitiveUserData(u); return u; })
                .ToList();
        }

        if (_roleDb != null && sections.Roles)
        {
            var allRoles = await LoadAllRolesAsync();
            export.Roles = realmName is null
                ? allRoles
                : allRoles.Where(r => (r.Name ?? "").BelongsToRealm(realmName)).ToList();
        }

        if (_clientDb != null && sections.Clients)
        {
            var allClients = (await _clientDb.GetAllClients()).ToList();
            export.Clients = realmName is null
                ? allClients
                : allClients.Where(c => c.ClientId.BelongsToRealm(realmName)).ToList();
        }

        if (_resourceDb != null && sections.Resources)
        {
            var allApis = (await _resourceDb.GetAllApiResources()).ToList();
            var allIdentities = (await _resourceDb.GetAllIdentityResources()).ToList();

            export.ApiResources = realmName is null
                ? allApis
                : allApis.Where(a => a.Name.BelongsToRealm(realmName)).ToList();

            export.IdentityResources = realmName is null
                ? allIdentities
                : allIdentities.Where(i => i.Name.BelongsToRealm(realmName)).ToList();
        }

        var json = JsonConvert.SerializeObject(export, Formatting.Indented);
        var bytes = Encoding.UTF8.GetBytes(json);
        var filename = realmName is null
            ? $"is-net-export-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json"
            : $"is-net-export-{realmName}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json";
        return File(bytes, "application/json", filename);
    }

    public async Task<IActionResult> OnPostImportAsync()
    {
        if (!_configuration.AllowDataTransfer())
            return NotFound();

        if (ImportFile is null || ImportFile.Length == 0)
        {
            StatusMessage = "Error: No file selected.";
            return Page();
        }

        IdentityServerExportModel export;
        try
        {
            using var stream = ImportFile.OpenReadStream();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var json = await reader.ReadToEndAsync();
            export = JsonConvert.DeserializeObject<IdentityServerExportModel>(json)
                     ?? throw new Exception("File could not be parsed as an IdentityServer export.");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: Could not read import file — {ex.Message}";
            return Page();
        }

        var (realmName, realmDomains) = await GetCurrentRealmInfoAsync();
        var sections = await GetAllowedSectionsAsync();
        var summary = new ImportSummary();
        ReportSkippedSections(export, sections, summary);

        // Roles first — users may reference them.
        if (_roleDb != null && sections.Roles)
        {
            foreach (var role in export.Roles ?? [])
            {
                if (!ItemAllowedForRealm(role.Name, realmName)) { summary.FilteredOut++; continue; }
                try
                {
                    var existing = await _roleDb.FindByNameAsync(role.NormalizedName ?? role.Name?.ToUpperInvariant() ?? "", CancellationToken.None);
                    if (existing != null) { summary.RolesSkipped++; continue; }
                    role.Id ??= Guid.NewGuid().ToString();
                    await _roleDb.CreateAsync(role, CancellationToken.None);
                    summary.RolesImported++;
                }
                catch (Exception ex)
                {
                    summary.Errors.Add($"Role '{role.Name}': {ex.Message}");
                }
            }
        }

        // Roles of each target realm, loaded once (after the role import above, so freshly imported
        // roles are assignable).
        var roleCache = new Dictionary<string, ISet<string>>(StringComparer.Ordinal);

        if (_userDb != null && sections.Users)
        {
            foreach (var user in export.Users ?? [])
            {
                if (!UserDomainInRealm(user, realmDomains)) { summary.FilteredOut++; continue; }
                try
                {
                    var existing = await _userDb.FindByNameAsync(user.NormalizedUserName ?? user.UserName?.ToUpperInvariant() ?? "", CancellationToken.None);
                    if (existing != null) { summary.UsersSkipped++; continue; }
                    await SanitizeUserAsync(user, realmName, sections, roleCache, summary);
                    user.Id ??= Guid.NewGuid().ToString();
                    await _userDb.CreateAsync(user, CancellationToken.None);
                    summary.UsersImported++;
                }
                catch (Exception ex)
                {
                    summary.Errors.Add($"User '{user.UserName}': {ex.Message}");
                }
            }
        }

        if (_resourceDb != null && sections.Resources)
        {
            foreach (var api in export.ApiResources ?? [])
            {
                if (!ItemAllowedForRealm(api.Name, realmName)) { summary.FilteredOut++; continue; }
                try
                {
                    var existing = await _resourceDb.FindApiResourceAsync(api.Name);
                    if (existing != null) { summary.ResourcesSkipped++; continue; }
                    foreach (var scope in DataTransferImportGuard.FilterApiResourceScopes(api, realmName))
                        summary.Rejected.Add($"API resource '{api.Name}': scope '{scope}' removed");
                    await _resourceDb.AddApiResourceAsync(api);
                    summary.ResourcesImported++;
                }
                catch (Exception ex)
                {
                    summary.Errors.Add($"API resource '{api.Name}': {ex.Message}");
                }
            }

            foreach (var identity in export.IdentityResources ?? [])
            {
                if (!ItemAllowedForRealm(identity.Name, realmName)) { summary.FilteredOut++; continue; }
                try
                {
                    var existing = await _resourceDb.FindIdentityResource(identity.Name);
                    if (existing != null) { summary.ResourcesSkipped++; continue; }
                    await _resourceDb.AddIdentityResourceAsync(identity);
                    summary.ResourcesImported++;
                }
                catch (Exception ex)
                {
                    summary.Errors.Add($"Identity resource '{identity.Name}': {ex.Message}");
                }
            }
        }

        // Clients last — their scopes may reference the resources imported above.
        if (_clientDb != null && sections.Clients)
        {
            foreach (var client in export.Clients ?? [])
            {
                if (!ItemAllowedForRealm(client.ClientId, realmName)) { summary.FilteredOut++; continue; }
                try
                {
                    var existing = await _clientDb.FindClientByIdAsync(client.ClientId);
                    if (existing != null) { summary.ClientsSkipped++; continue; }
                    await SanitizeClientAsync(client, realmName, summary);
                    await _clientDb.AddClientAsync(client);
                    summary.ClientsImported++;
                }
                catch (Exception ex)
                {
                    summary.Errors.Add($"Client '{client.ClientId}': {ex.Message}");
                }
            }
        }

        LastImport = summary;

        StatusMessage = summary.Errors.Count == 0
            ? $"Import completed: {summary.UsersImported} users, {summary.RolesImported} roles, " +
              $"{summary.ClientsImported} clients, {summary.ResourcesImported} resources imported."
            : $"Import completed with {summary.Errors.Count} error(s). See details below.";
        if (summary.SkippedSections.Count > 0)
            StatusMessage += $" {summary.SkippedSections.Count} area(s) skipped (missing admin role).";
        if (summary.Rejected.Count > 0)
            StatusMessage += $" {summary.Rejected.Count} item(s) were not permitted and removed.";

        summary.TruncateLists();

        TempData["ImportSummaryJson"] = JsonConvert.SerializeObject(summary);
        return RedirectToPage();
    }

    // ------------------------------------------------------------------
    // Import sanitizing (security finding H3): an import must never grant more than the
    // corresponding admin pages would.

    private async Task SanitizeUserAsync(
        ApplicationUser user,
        string? realmName,
        DataTransferSections sections,
        Dictionary<string, ISet<string>> roleCache,
        ImportSummary summary)
    {
        var label = user.UserName ?? user.Email ?? user.Id ?? "?";

        // A fresh security stamp: the imported account must not share session/token validity
        // with the source instance's account.
        user.SecurityStamp = Guid.NewGuid().ToString("N").ToUpperInvariant();

        // 2FA secrets are only taken over by the system admin; otherwise the user re-enrolls.
        if (realmName is not null && DataTransferImportGuard.StripTwoFactorData(user))
            summary.Rejected.Add($"User '{label}': 2FA data (authenticator key / recovery codes) not imported - system admin only");

        foreach (var claim in DataTransferImportGuard.RemoveRoleClaims(user))
            summary.Rejected.Add($"User '{label}': role claim '{claim}' removed");

        if (user.Roles is null || user.Roles.Count == 0)
            return;

        // Assigning roles needs the role-administrator capability (same as Users/EditUser/UserRoles).
        if (!sections.Roles)
        {
            foreach (var role in user.Roles)
                summary.Rejected.Add($"User '{label}': role '{role}' removed (role-administrator required)");
            user.Roles = null;
            return;
        }

        var allowed = await GetAssignableRolesAsync(user, realmName, roleCache);
        foreach (var role in DataTransferImportGuard.FilterUserRoles(user, allowed))
            summary.Rejected.Add($"User '{label}': role '{role}' removed (not available in the user's realm)");
    }

    private async Task<DataTransferSections> GetAllowedSectionsAsync()
    {
        // Fail closed: without an authorization service nothing can be verified.
        if (_authorizationService is null)
            return DataTransferSections.None;

        async Task<bool> Allowed(string policy, bool denied)
            => !denied && (await _authorizationService.AuthorizeAsync(User, policy)).Succeeded;

        return new DataTransferSections(
            Users: await Allowed(DataTransferSections.UserPolicy, _configuration.DenyAdminUsers()),
            Roles: await Allowed(DataTransferSections.RolePolicy, _configuration.DenyAdminRoles()),
            Clients: await Allowed(DataTransferSections.ClientPolicy, _configuration.DenyAdminClients()),
            Resources: await Allowed(DataTransferSections.ResourcePolicy, _configuration.DenyAdminResources()));
    }

    private static void ReportSkippedSections(IdentityServerExportModel export, DataTransferSections sections, ImportSummary summary)
    {
        void Report(bool allowed, int count, string area, string role)
        {
            if (!allowed && count > 0)
                summary.SkippedSections.Add($"{area}: {count} entries skipped - requires the {role} role");
        }

        Report(sections.Roles, export.Roles?.Count() ?? 0, "Roles", "role-administrator");
        Report(sections.Users, export.Users?.Count() ?? 0, "Users", "user-administrator");
        Report(sections.Resources, (export.ApiResources?.Count() ?? 0) + (export.IdentityResources?.Count() ?? 0), "Resources", "resource-administrator");
        Report(sections.Clients, export.Clients?.Count() ?? 0, "Clients", "client-administrator");
    }

    // Same rule as Users/EditUser/UserRoles: the roles that exist in the USER's realm (derived from
    // its e-mail domain). A realm admin only imports users of its own realm (domain filter), so for
    // it that is always its own realm; the system admin gets the global roles for global users and
    // role@realm for realm users — never global system roles for a realm user.
    private async Task<ISet<string>> GetAssignableRolesAsync(
        ApplicationUser user,
        string? realmName,
        Dictionary<string, ISet<string>> roleCache)
    {
        if (_roleDb is null)
            return new HashSet<string>(StringComparer.Ordinal);

        var targetRealm = realmName;
        if (targetRealm is null && _realmUserScope is not null)
            targetRealm = await _realmUserScope.GetUserRealmAsync(user, CancellationToken.None);

        var key = targetRealm ?? "";
        if (roleCache.TryGetValue(key, out var cached))
            return cached;

        List<ApplicationRole> roles;
        using (RealmScopeOverride.Begin(targetRealm))
        {
            roles = await LoadAllRolesAsync();
        }

        var set = new HashSet<string>(
            roles.Select(r => string.IsNullOrEmpty(r.Name) ? r.Id : r.Name)
                 .Where(n => !string.IsNullOrEmpty(n))!,
            StringComparer.Ordinal);
        roleCache[key] = set;
        return set;
    }

    // Same rule as Clients/EditClient/Scopes, evaluated for the client's realm: the realm admin's own
    // realm (un-suffixed client ids are scoped to it on write), for the system admin the realm in the
    // client id (global client => global scopes only).
    private async Task SanitizeClientAsync(ClientModel client, string? realmName, ImportSummary summary)
    {
        if (client.AllowedScopes is null || client.AllowedScopes.Count == 0)
            return;

        var targetRealm = realmName ?? client.ClientId.GetRealm();

        IEnumerable<ApiResourceModel> apis = [];
        IEnumerable<IdentityResourceModel> identities = [];
        if (_resourceDb != null)
        {
            apis = await _resourceDb.GetAllApiResources() ?? [];
            identities = await _resourceDb.GetAllIdentityResources() ?? [];
        }

        var assignable = DataTransferImportGuard.GetAssignableClientScopes(targetRealm, apis, identities);
        foreach (var scope in DataTransferImportGuard.FilterClientScopes(client, assignable))
            summary.Rejected.Add($"Client '{client.ClientId}': scope '{scope}' removed (not assignable in its realm)");
    }

    // ------------------------------------------------------------------

    private async Task<List<ApplicationUser>> LoadAllUsersAsync()
    {
        var result = new List<ApplicationUser>();
        const int batch = 500;
        int skip = 0;
        List<ApplicationUser> page;
        do
        {
            page = (await _userDb!.GetUsersAsync(batch, skip, CancellationToken.None)).ToList();
            result.AddRange(page);
            skip += batch;
        }
        while (page.Count == batch);
        return result;
    }

    private async Task<List<ApplicationRole>> LoadAllRolesAsync()
    {
        var result = new List<ApplicationRole>();
        const int batch = 500;
        int skip = 0;
        List<ApplicationRole> page;
        do
        {
            page = (await _roleDb!.GetRolesAsync(batch, skip, CancellationToken.None)).ToList();
            result.AddRange(page);
            skip += batch;
        }
        while (page.Count == batch);
        return result;
    }

    // Returns realm name and domains set. Domains set is empty = system admin (no filter).
    private async Task<(string? name, HashSet<string> domains)> GetCurrentRealmInfoAsync()
    {
        if (_realmContext is null)
            return (null, []);

        var realm = await _realmContext.GetCurrentRealmAsync();
        if (realm is null)
            return (null, []);

        CurrentRealm = realm.Name;
        var domains = new HashSet<string>(
            realm.Domains?.Select(d => d.ToLowerInvariant()) ?? [],
            StringComparer.OrdinalIgnoreCase);
        return (realm.Name, domains);
    }

    /// <summary>
    /// For realm admins: allows items that either belong to the current realm
    /// OR have no realm suffix (the DB layer will scope them on write).
    /// Blocks global reserved names and items from a different realm.
    /// For system admins (realmName == null): always true.
    /// </summary>
    private static bool ItemAllowedForRealm(string? name, string? realmName)
    {
        if (realmName is null) return true;
        // Standard OIDC resources are globally provided — no action needed.
        if (name.IsGlobalReservedName()) return false;
        var itemRealm = name.GetRealm();
        // Allow un-namespaced items (will be auto-scoped) or exact realm match.
        return itemRealm is null || string.Equals(itemRealm, realmName, StringComparison.Ordinal);
    }

    private static bool UserDomainInRealm(ApplicationUser user, HashSet<string> realmDomains)
    {
        // Empty set = system admin = no filter.
        if (realmDomains.Count == 0) return true;
        var email = user.Email ?? user.UserName ?? "";
        var at = email.LastIndexOf('@');
        if (at <= 0 || at == email.Length - 1) return false;
        return realmDomains.Contains(email.Substring(at + 1).ToLowerInvariant());
    }

    // ------------------------------------------------------------------
    // CSV import

    public async Task<IActionResult> OnPostImportCsvAsync()
    {
        if (!_configuration.AllowDataTransfer())
            return NotFound();

        if (ImportCsvFile is null || ImportCsvFile.Length == 0)
        {
            StatusMessage = "Error: No CSV file selected.";
            return Page();
        }

        if (_userDb is null)
        {
            StatusMessage = "Error: No user database available.";
            return Page();
        }

        var csvSections = await GetAllowedSectionsAsync();
        if (!csvSections.Users)
        {
            StatusMessage = "Error: Importing users requires the user-administrator role.";
            return RedirectToPage();
        }

        string csvContent;
        using (var stream = ImportCsvFile.OpenReadStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
            csvContent = await reader.ReadToEndAsync();

        List<ApplicationUser> users;
        List<string> parseErrors;
        try
        {
            (users, parseErrors) = ParseUsersCsv(csvContent);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error: Could not parse CSV — {ex.Message}";
            return Page();
        }

        var (csvRealmName, realmDomains) = await GetCurrentRealmInfoAsync();

        var summary = new ImportSummary();
        summary.Errors.AddRange(parseErrors);
        var roleCache = new Dictionary<string, ISet<string>>(StringComparer.Ordinal);

        foreach (var user in users)
        {
            if (!UserDomainInRealm(user, realmDomains)) { summary.FilteredOut++; continue; }
            try
            {
                var existing = await _userDb.FindByEmailAsync(user.NormalizedEmail ?? "", CancellationToken.None);
                if (existing != null) { summary.UsersSkipped++; continue; }
                await SanitizeUserAsync(user, csvRealmName, csvSections, roleCache, summary);
                await _userDb.CreateAsync(user, CancellationToken.None);
                summary.UsersImported++;
            }
            catch (Exception ex)
            {
                summary.Errors.Add($"User '{user.UserName}': {ex.Message}");
            }
        }

        StatusMessage = summary.Errors.Count == 0
            ? $"CSV import completed: {summary.UsersImported} users imported, {summary.UsersSkipped} skipped."
            : $"CSV import completed with {summary.Errors.Count} error(s): {summary.UsersImported} imported, {summary.UsersSkipped} skipped.";
        if (summary.Rejected.Count > 0)
            StatusMessage += $" {summary.Rejected.Count} item(s) were not permitted and removed.";

        summary.TruncateLists();

        TempData["ImportSummaryJson"] = JsonConvert.SerializeObject(summary);
        return RedirectToPage();
    }

    private static (List<ApplicationUser> users, List<string> errors) ParseUsersCsv(string csv)
    {
        var users = new List<ApplicationUser>();
        var errors = new List<string>();

        var lines = csv.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2)
            return (users, errors);

        var headers = SplitCsvLine(lines[0])
            .Select(h => h.Trim().ToLowerInvariant())
            .ToArray();

        int ColIdx(params string[] names)
        {
            foreach (var name in names)
            {
                var idx = Array.IndexOf(headers, name);
                if (idx >= 0) return idx;
            }
            return -1;
        }

        int emailIdx = ColIdx("email");
        int hashIdx  = ColIdx("passwordhash", "password_hash");
        int firstIdx = ColIdx("firstname", "first_name", "givenname", "given_name");
        int lastIdx  = ColIdx("lastname", "last_name", "familyname", "family_name");
        int rolesIdx = ColIdx("roles", "role");

        if (emailIdx < 0)
            throw new Exception("Required column 'Email' not found in CSV header.");
        if (hashIdx < 0)
            throw new Exception("Required column 'PasswordHash' not found in CSV header.");

        for (int i = 1; i < lines.Length; i++)
        {
            var cells = SplitCsvLine(lines[i]);
            if (cells.Length <= emailIdx) continue;

            var email = cells[emailIdx].Trim();
            if (string.IsNullOrWhiteSpace(email)) continue;

            var hash = hashIdx < cells.Length ? cells[hashIdx].Trim() : "";
            if (string.IsNullOrWhiteSpace(hash))
            {
                errors.Add($"Line {i + 1}: '{email}' skipped — no PasswordHash.");
                continue;
            }

            string firstName, lastName;
            if (firstIdx >= 0 && firstIdx < cells.Length && !string.IsNullOrWhiteSpace(cells[firstIdx]))
            {
                firstName = cells[firstIdx].Trim();
                lastName  = lastIdx >= 0 && lastIdx < cells.Length ? cells[lastIdx].Trim() : "";
            }
            else
            {
                (firstName, lastName) = DeriveNameFromEmail(email);
            }

            var roleList = rolesIdx >= 0 && rolesIdx < cells.Length
                ? cells[rolesIdx].Split(',', StringSplitOptions.RemoveEmptyEntries)
                                 .Select(r => r.Trim())
                                 .Where(r => r.Length > 0)
                                 .ToList()
                : new List<string>();

            var user = new ApplicationUser
            {
                Id                 = Guid.NewGuid().ToString(),
                UserName           = email,
                NormalizedUserName = email.ToUpperInvariant(),
                Email              = email,
                NormalizedEmail    = email.ToUpperInvariant(),
                EmailConfirmed     = true,
                PasswordHash       = hash,
                Roles              = roleList.Count > 0 ? roleList : null,
            };

            user.Claims = new List<Claim>
            {
                new Claim("given_name",  Capitalize(firstName)),
                new Claim("family_name", Capitalize(lastName)),
            };

            users.Add(user);
        }

        return (users, errors);
    }

    private static string[] SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ';' && !inQuotes)
            {
                fields.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }
        fields.Add(sb.ToString());
        return [.. fields];
    }

    private static (string firstName, string lastName) DeriveNameFromEmail(string email)
    {
        var at = email.IndexOf('@');
        var local  = at > 0 ? email[..at]      : email;
        var domain = at > 0 ? email[(at + 1)..] : "";

        var sepIdx = local.IndexOfAny(['.', '-']);
        if (sepIdx > 0)
            return (local[..sepIdx], local[(sepIdx + 1)..]);

        return (local, domain);
    }

    private static string Capitalize(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];
}

/// <summary>Which DataTransfer areas the caller may export/import.</summary>
public sealed record DataTransferSections(bool Users, bool Roles, bool Clients, bool Resources)
{
    public const string UserPolicy = "admin-user-policy";
    public const string RolePolicy = "admin-role-policy";
    public const string ClientPolicy = "admin-client-policy";
    public const string ResourcePolicy = "admin-resource-policy";

    public static readonly DataTransferSections None = new(false, false, false, false);

    public bool Any => Users || Roles || Clients || Resources;
}

public class ImportSummary
{
    public int UsersImported { get; set; }
    public int UsersSkipped { get; set; }
    public int RolesImported { get; set; }
    public int RolesSkipped { get; set; }
    public int ClientsImported { get; set; }
    public int ClientsSkipped { get; set; }
    public int ResourcesImported { get; set; }
    public int ResourcesSkipped { get; set; }
    /// <summary>Items skipped because they don't belong to the current realm.</summary>
    public int FilteredOut { get; set; }
    /// <summary>Whole areas not imported because the caller lacks the corresponding admin role.</summary>
    public List<string> SkippedSections { get; set; } = [];
    /// <summary>Roles, claims and scopes removed from imported items because the target realm does not permit them.</summary>
    public List<string> Rejected { get; set; } = [];
    public List<string> Errors { get; set; } = [];

    // The summary travels in TempData (cookie) — keep it bounded.
    private const int MaxListEntries = 100;

    public void TruncateLists()
    {
        Truncate(Rejected);
        Truncate(SkippedSections);
        Truncate(Errors);
    }

    private static void Truncate(List<string> list)
    {
        if (list.Count <= MaxListEntries) return;
        var more = list.Count - MaxListEntries;
        list.RemoveRange(MaxListEntries, more);
        list.Add($"... and {more} more");
    }
}
