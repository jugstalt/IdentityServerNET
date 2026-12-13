using IdentityServerNET.Abstractions.Cryptography;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Models;
using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Servivces.DbContext;
using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace IdentityServerNET.Services.SecretsVault;

public class SecretsVaultManager
{
    private readonly ISecretsVaultDbContext _secretsVaultDb;
    private readonly IVaultSecretCryptoService _vaultSecrtesCryptoService;

    public SecretsVaultManager(
        ISecretsVaultDbContext secretsVaultDb = null,
        IVaultSecretCryptoService vaultSecrtesCryptoService = null)
    {
        _secretsVaultDb = secretsVaultDb;
        _vaultSecrtesCryptoService = vaultSecrtesCryptoService;
    }

    /// <summary>
    /// Resolves a secret path <c>locker/secret[/versionTimeStamp]</c>. The path is validated strictly
    /// (see <see cref="SecretsVaultNames.TryParsePath"/>); error messages never echo the path or
    /// store internals back to the caller.
    /// </summary>
    async public Task<VaultSecretVersion> GetSecretVersion(string path)
    {
        if (_secretsVaultDb == null || _vaultSecrtesCryptoService == null)
        {
            throw new ArgumentException("Scretsvault not initialized. No SecretsVaultDbContext or VautlSecretCryptService definied");
        }

        if (!SecretsVaultNames.TryParsePath(path, out string lockerName, out string secretName, out long? versionTimeStamp))
        {
            throw new StatusMessageException("Invalid secrets vault path");
        }

        VaultSecretVersion secretVersion = null;
        try
        {
            if (versionTimeStamp.HasValue)
            {
                secretVersion = await _secretsVaultDb.GetSecretVersionAsync(lockerName, secretName, versionTimeStamp.Value, CancellationToken.None);
            }
            else
            {
                secretVersion = (await _secretsVaultDb.GetVaultSecretVersionsAsync(lockerName, secretName, CancellationToken.None))
                                    .OrderByDescending(s => s.VersionTimeStamp)
                                    .FirstOrDefault();
            }
        }
        catch (Exception ex) when (ex is StatusMessageException || ex is System.IO.IOException)
        {
            // not found, invalid name, ... -> do not leak details
            secretVersion = null;
        }

        if (secretVersion == null)
        {
            throw new StatusMessageException("Secret not found");
        }

        secretVersion.Secret =
            _vaultSecrtesCryptoService.DecryptText(secretVersion.Secret, Encoding.Unicode);

        return secretVersion;
    }
}
