using IdentityServer4.Models;
using IdentityServer4.Validation;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Models;
using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Services.SecretsVault;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace IdentityServerNET.Services.Validators;

public class SecretsVaultSecretValidator : ISecretValidator
{
    private SecretsVaultManager _secretsVaultManager;

    public SecretsVaultSecretValidator(SecretsVaultManager secretsVaultManager)
    {
        _secretsVaultManager = secretsVaultManager;
    }

    async public Task<SecretValidationResult> ValidateAsync(IEnumerable<Secret> secrets, ParsedSecret parsedSecret)
    {
        foreach (var secret in secrets
                 .Where(s => "SecretsVault-Secret".Equals(s.Type, StringComparison.CurrentCultureIgnoreCase)))
        {
            // H4: a client may only reference lockers of its own realm (global clients -> global
            // lockers). Otherwise a realm client could be pointed at a foreign locker and the token
            // endpoint would become an oracle for that locker's secrets.
            if (!SecretsVaultNames.TryParsePath(secret.Value, out string lockerName, out _, out _) ||
                !SecretsVaultNames.IsLockerAccessibleForClient(lockerName, parsedSecret?.Id))
            {
                continue;
            }

            VaultSecretVersion secretsVersion;
            try
            {
                secretsVersion = await _secretsVaultManager.GetSecretVersion(secret.Value);
            }
            catch (StatusMessageException)
            {
                continue;  // unknown/removed secret -> just not a match
            }

            if (SecretEquals(parsedSecret.Credential?.ToString(), secretsVersion?.Secret))
            {
                return new SecretValidationResult()
                {
                    Success = true
                };
            }
        }

        var result = new SecretValidationResult()
        {
            Success = false
        };

        return result;
    }

    /// <summary>
    /// Constant-time comparison (over the UTF-8 bytes) so the time a mismatch takes does not leak
    /// how many leading characters of the vault secret were guessed correctly.
    /// </summary>
    public static bool SecretEquals(string? provided, string? expected)
    {
        if (provided is null || expected is null)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(provided),
            Encoding.UTF8.GetBytes(expected));
    }
}
