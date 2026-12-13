using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Abstractions.Services;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Extensions;
using IdentityServerNET.Models.Extensions;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Admin.Pages.Clients.EditClient;

public class ScopesModel : EditClientPageModel
{
    public ScopesModel(IClientDbContext clientDbContext, IResourceDbContext resourceDbContext, IRealmContext realmContext)
         : base(clientDbContext)
    {
        _resourceDb = resourceDbContext as IResourceDbContextModify;
        _realmContext = realmContext;
    }

    private IResourceDbContextModify _resourceDb = null;
    private IRealmContext _realmContext;

    // Assignment rules are shared with the DataTransfer import — see RealmScopeAssignmentRules.
    private static bool IsAssignable(string resourceName, string realm)
        => RealmScopeAssignmentRules.IsIdentityResourceAssignable(resourceName, realm);

    private static bool IsApiResourceAssignable(string resourceName, string realm)
        => RealmScopeAssignmentRules.IsApiResourceAssignable(resourceName, realm);

    private static bool IsScopeAssignable(string resourceName, string scopeName, string realm)
        => RealmScopeAssignmentRules.IsApiScopeAssignable(resourceName, scopeName, realm);

    public string[] IdentityResourceScopes = null;
    public string[] ApiResouceScopes = null;

    async public Task<IActionResult> OnGetAsync(string id)
    {
        await LoadCurrentClientAsync(id);

        List<ResourceScope> resourceScopes = new List<ResourceScope>();
        if (_resourceDb != null)
        {
            var realm = await _realmContext.GetCurrentRealmNameAsync();

            var identityResources = this.CurrentClient.AllowedGrantTypes.Contains("authorization_code")
                ? (await _resourceDb.GetAllIdentityResources()).Where(r => IsAssignable(r.Name, realm)).ToArray()
                : null;

            var apiResources = this.CurrentClient.AllowedGrantTypes.Contains("client_credentials")
                ? (await _resourceDb.GetAllApiResources()).Where(r => IsApiResourceAssignable(r.Name, realm)).ToArray()
                : null;

            IdentityResourceScopes = identityResources?
                .Select(s => s.Name)
                .ToArray() ?? new string[0];
            ApiResouceScopes = apiResources?
                .Where(m => m.Scopes != null)
                .SelectMany(m => m.Scopes.Where(s => IsScopeAssignable(m.Name, s.Name, realm)).Select(s => s.Name))
                .ToArray() ?? new string[0];

            if (identityResources != null)
            {
                resourceScopes.AddRange(identityResources
                    .Where(i => this.CurrentClient.AllowedScopes == null || !this.CurrentClient.AllowedScopes.Contains(i.Name))
                    .Select(i =>
                           new ResourceScope()
                           {
                               ResourceType = "Identity",
                               Name = i.Name,
                               DisplayName = i.DisplayName
                           }));
            }
            if (apiResources != null)
            {
                foreach (var apiResource in apiResources.Where(a => a.Scopes != null))
                {
                    resourceScopes.AddRange(apiResource.Scopes
                        .Where(s => IsScopeAssignable(apiResource.Name, s.Name, realm))
                        .Where(s => this.CurrentClient.AllowedScopes == null || !this.CurrentClient.AllowedScopes.Contains(s.Name))
                        .Select(s =>
                            new ResourceScope()
                            {
                                ResourceType = "API",
                                Name = s.Name,
                                DisplayName = s.DisplayName
                            }));
                }
            }
        }


        PossibleResourceScopes = resourceScopes.Count() > 0 ? resourceScopes : null;

        this.Input = new NewScopeModel()
        {
            ClientId = CurrentClient.ClientId
        };

        return Page();
    }

    async public Task<IActionResult> OnPostRemoveAsync(string id, string scopeName)
    {
        return await SecureHandlerAsync(async () =>
        {
            await LoadCurrentClientAsync(id);

            this.CurrentClient.AllowedScopes = this.CurrentClient
                                                    .AllowedScopes
                                                    .Where(s => s != scopeName)
                                                    .ToArray();

            await _clientDb.UpdateClientAsync(this.CurrentClient, new[] { "AllowedScopes" });
        }
        , onFinally: () => RedirectToPage(new { id = id })
        , $"Successfully removed scope {scopeName}");
    }

    async public Task<IActionResult> OnPostAddAsync(string id, string scopeName)
    {
        return await SecureHandlerAsync(async () =>
        {
            await LoadCurrentClientAsync(id);

            if (!String.IsNullOrWhiteSpace(scopeName))
            {
                await EnsureScopeGrantAllowedAsync(scopeName);

                List<string> allowedScopes = new List<string>();
                if (this.CurrentClient.AllowedScopes != null)
                {
                    allowedScopes.AddRange(this.CurrentClient.AllowedScopes);
                }

                if (!allowedScopes.Contains(scopeName.ToLower()))
                {
                    allowedScopes.Add(scopeName.ToLower());
                    this.CurrentClient.AllowedScopes = allowedScopes.ToArray();

                    await _clientDb.UpdateClientAsync(this.CurrentClient, new[] { "AllowedScopes" });
                }
            }
        }
        , onFinally: () => RedirectToPage(new { id = id })
        , successMessage: $"Scope '{scopeName}' addes successfully");
    }


    async public Task<IActionResult> OnPostAsync()
    {
        return await SecureHandlerAsync(async () =>
        {
            await LoadCurrentClientAsync(Input.ClientId);

            if (!String.IsNullOrWhiteSpace(Input.ScopeName))
            {
                await EnsureScopeGrantAllowedAsync(Input.ScopeName);

                List<string> allowedScopes = new List<string>();
                if (this.CurrentClient.AllowedScopes != null)
                {
                    allowedScopes.AddRange(this.CurrentClient.AllowedScopes);
                }

                if (!allowedScopes.Contains(Input.ScopeName.ToLower()))
                {
                    allowedScopes.Add(Input.ScopeName.ToLower());
                    this.CurrentClient.AllowedScopes = allowedScopes.ToArray();

                    await _clientDb.UpdateClientAsync(this.CurrentClient, new[] { "AllowedScopes" });
                }
            }
        }
        , onFinally: () => RedirectToPage(new { id = Input.ClientId })
        , successMessage: $"Scope '{Input.ScopeName}' addes successfully");
    }

    // Defense in depth: reject a "secrets-vault.*" scope for another realm's (or the system's) locker
    // even if it was submitted directly (crafted URL/form) rather than picked from the filtered list.
    private async Task EnsureScopeGrantAllowedAsync(string scopeName)
    {
        if (scopeName.StartsWith("secrets-vault.", StringComparison.OrdinalIgnoreCase))
        {
            var realm = await _realmContext.GetCurrentRealmNameAsync();
            if (!RealmScopeAssignmentRules.IsSecretsVaultScopeGrantAllowed(scopeName, realm))
            {
                throw new StatusMessageException($"Scope '{scopeName}' does not belong to your realm.");
            }
        }
    }

    [BindProperty]
    public NewScopeModel Input { get; set; }

    public IEnumerable<ResourceScope> PossibleResourceScopes { get; set; }

    public class NewScopeModel
    {
        public string ClientId { get; set; }
        public string ScopeName { get; set; }
    }

    public class ResourceScope
    {
        public string Name { get; set; }
        public string DisplayName { get; set; }
        public string ResourceType { get; set; }
    }
}
