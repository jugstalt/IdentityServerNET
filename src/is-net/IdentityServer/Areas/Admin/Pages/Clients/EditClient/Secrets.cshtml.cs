using IdentityServerNET.Models.Extensions;
using Duende.IdentityModel;
using IdentityServer4.Models;
using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Extensions;
using IdentityServerNET.Models.IdentityServerWrappers;
using IdentityServerNET.Services.SecretsVault;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Admin.Pages.Clients.EditClient;

public class SecretsModel : EditClientPageModel
{
    private readonly SecretsVaultManager _secretsVaultManager;

    public SecretsModel(
        IClientDbContext clientDbContext,
        SecretsVaultManager secretsVaultManager)
         : base(clientDbContext)
    {
        _secretsVaultManager = secretsVaultManager;
    }

    async public Task<IActionResult> OnGetAsync(string id)
    {
        await LoadCurrentClientAsync(id);

        //IdentityServerConstants.SecretTypes.

        Input = new NewSecretModel()
        {
            ClientId = id,
            SecretType = IdentityServer4.IdentityServerConstants.SecretTypes.SharedSecret
        };

        return Page();
    }

    async public Task<IActionResult> OnPostAsync()
    {
        return await SecureHandlerAsync(async () =>
        {
            await LoadCurrentClientAsync(Input.ClientId);

            var inputSecret = Input.Secret.Trim();

            switch (Input.SecretType)
            {
                case IdentityServer4.IdentityServerConstants.SecretTypes.SharedSecret:
                    inputSecret = inputSecret.Sha256();
                    break;
                case IdentityServer4.IdentityServerConstants.SecretTypes.X509CertificateBase64:
                    inputSecret = inputSecret.ParseCertBase64String();
                    break;
                case IdentityServerNET.IdentityServerConstants.SecretTypes.SecretsVaultSecret:
                    // H4: a client may only reference a locker of its own realm
                    if (!SecretsVaultNames.TryParsePath(inputSecret, out string lockerName, out _, out _) ||
                        !SecretsVaultNames.IsLockerAccessibleForClient(lockerName, this.CurrentClient?.ClientId))
                    {
                        throw new StatusMessageException("Invalid secrets vault path. Use locker/secret[/version] with a locker of the client's realm.");
                    }

                    try
                    {
                        var secretsVersion = await _secretsVaultManager.GetSecretVersion(inputSecret);
                        if (secretsVersion == null)
                        {
                            throw new StatusMessageException("Secret not found in secrets vault");
                        }
                    }
                    catch (StatusMessageException)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        throw new StatusMessageException("Unable to resolve secret in secrets vault");
                    }

                    break;
                default:
                    throw new Exception("Unknown secret type");
            }

            if (!String.IsNullOrWhiteSpace(Input.Secret))
            {
                var secret = new SecretModel()
                {
                    Type = Input.SecretType,
                    Value = inputSecret,
                    Description = $"{Input.SecretDescription} (created {DateTime.Now.ToShortDateString()} {DateTime.Now.ToLongTimeString()})",
                    Expiration = Input.Expiration
                };

                List<SecretModel> clientSecrets = new List<SecretModel>();
                if (this.CurrentClient.ClientSecrets != null)
                {
                    clientSecrets.AddRange(this.CurrentClient.ClientSecrets);
                }
                clientSecrets.Add(secret);

                this.CurrentClient.ClientSecrets = clientSecrets.ToArray();
                await _clientDb.UpdateClientAsync(this.CurrentClient, new[] { "ClientSecrets" });
            }
        }
        , onFinally: () => RedirectToPage(new { id = Input.ClientId })
        , successMessage: "Secrets updated successfully");
    }

    async public Task<IActionResult> OnPostRemoveAsync(string id, int secretIndex, string secretHash)
    {
        return await SecureHandlerAsync(async () =>
        {
            await LoadCurrentClientAsync(id);

            if (this.CurrentClient.ClientSecrets != null && secretIndex >= 0 && this.CurrentClient.ClientSecrets.Count() > secretIndex)
            {
                var deleteSecret = this.CurrentClient.ClientSecrets.ToArray()[secretIndex];
                if (deleteSecret.Value.ToSha256().StartsWith(secretHash))
                {
                    this.CurrentClient.ClientSecrets = this.CurrentClient.ClientSecrets
                                                                .Where(s => s != deleteSecret)
                                                                .ToArray();

                    await _clientDb.UpdateClientAsync(this.CurrentClient, new[] { "ClientSecrets" });
                }
            }
        }
        , onFinally: () => RedirectToPage(new { id = id })
        , successMessage: "Successfully removed secret");
    }

    [BindProperty]
    public NewSecretModel Input { get; set; }

    public class NewSecretModel
    {
        public string ClientId { get; set; }

        public string Secret { get; set; }
        public string SecretType { get; set; }
        public string SecretDescription { get; set; }
        public DateTime? Expiration { get; set; }
    }
}
