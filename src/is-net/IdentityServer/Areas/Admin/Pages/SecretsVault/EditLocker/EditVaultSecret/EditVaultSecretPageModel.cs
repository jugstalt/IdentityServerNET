using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Models;
using IdentityServerNET.Servivces.DbContext;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace IdentityServer.Areas.Admin.Pages.SecretsVault.EditLocker.EditVaultSecret;

public class EditVaultSecretPageModel : SecurePageModel, IEditVaultSecretPageModel
{
    public EditVaultSecretPageModel(
        ISecretsVaultDbContext roleDbContext)
    {
        _secretsVaultDb = roleDbContext;
    }

    protected ISecretsVaultDbContext _secretsVaultDb = null;

    async protected Task LoadCurrentSecretAsync(string lockerName, string id)
    {
        this.LockerName = lockerName;
        this.CurrentSecret = null;

        // check name + realm BEFORE touching the store: a foreign (or malformed) locker must not
        // even be enumerated
        if (!SecretsVaultNames.IsValidLockerName(lockerName) ||
            !SecretsVaultNames.IsValidSecretName(id) ||
            !await this.IsInCurrentRealmAsync(lockerName))
        {
            return;
        }

        this.CurrentSecret = (await _secretsVaultDb.GetVaultSecretsAsync(lockerName, CancellationToken.None))
                                    .Where(l => l.Name == id)
                                    .FirstOrDefault();
    }

    public string LockerName { get; private set; }
    public VaultSecret CurrentSecret { get; private set; }
}
