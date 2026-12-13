using System.Text;
using IdentityServer4.Models;
using IdentityServer4.Validation;
using IdentityServerNET.Abstractions.Cryptography;
using IdentityServerNET.Abstractions.Services;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Models;
using IdentityServerNET.Services.DbContext;
using IdentityServerNET.Services.SecretsVault;
using IdentityServerNET.Services.Validators;
using Microsoft.Extensions.Options;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// H4: <see cref="SecretsVaultManager.GetSecretVersion"/> must resolve exactly the locker named in
/// the first path segment (which is what the API authorizes on) and must not echo the path back;
/// <see cref="SecretsVaultSecretValidator"/> must not let a client use a locker of another realm.
/// </summary>
public sealed class SecretsVaultManagerTraversalTests : IDisposable
{
    private sealed class PlainVaultCrypto : IVaultSecretCryptoService
    {
        public string EncryptText(string text, Encoding? encoding = null) => text;
        public string DecryptText(string base64Text, Encoding? encoding = null) => base64Text;
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"isnet-vault-tests-{Guid.NewGuid():N}");
    private readonly SecretsVaultManager _manager;

    public SecretsVaultManagerTraversalTests()
    {
        var store = new FileBlobSecretsVaultDb(
            Options.Create(new SecretsVaultDbContextConfiguration { ConnectionString = Path.Combine(_root, "vault") }));

        store.CreateLockerAsync(new SecretsLocker { Name = "my-locker" }, default).GetAwaiter().GetResult();
        store.CreateVaultSecretAsync("my-locker", new VaultSecret { Name = "mine" }, default).GetAwaiter().GetResult();
        store.CreateVaultSecretVersionAsync("my-locker", "mine",
            new VaultSecretVersion { VersionTimeStamp = 1, Secret = "my-value" }, default).GetAwaiter().GetResult();

        store.CreateLockerAsync(new SecretsLocker { Name = "other-locker@acme" }, default).GetAwaiter().GetResult();
        store.CreateVaultSecretAsync("other-locker@acme", new VaultSecret { Name = "secret" }, default).GetAwaiter().GetResult();
        store.CreateVaultSecretVersionAsync("other-locker@acme", "secret",
            new VaultSecretVersion { VersionTimeStamp = 1, Secret = "foreign-value" }, default).GetAwaiter().GetResult();

        _manager = new SecretsVaultManager(store, new PlainVaultCrypto());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Theory]
    [InlineData("my-locker/mine")]
    [InlineData("my-locker/mine/1")]
    public async Task Legit_Path_Resolves(string path)
        => Assert.Equal("my-value", (await _manager.GetSecretVersion(path)).Secret);

    [Theory]
    [InlineData("my-locker/..\\other-locker@acme\\secret")]
    [InlineData("my-locker/..\\other-locker@acme\\secret/1")]
    [InlineData("my-locker/../other-locker@acme/secret")]
    [InlineData("my-locker/..")]
    [InlineData("../other-locker@acme/secret")]
    [InlineData("..\\vault\\other-locker@acme/secret")]
    [InlineData("my-locker/mine/..\\..\\other-locker@acme\\secret\\1")]
    public async Task Traversal_Payloads_Are_Rejected_Without_Echo(string path)
    {
        var ex = await Assert.ThrowsAsync<StatusMessageException>(() => _manager.GetSecretVersion(path));

        Assert.DoesNotContain(path, ex.Message);
        Assert.DoesNotContain("other-locker", ex.Message);
    }

    [Fact]
    public async Task Absolute_Path_Is_Rejected()
    {
        var abs = Path.Combine(_root, "vault", "other-locker@acme");
        await Assert.ThrowsAsync<StatusMessageException>(() => _manager.GetSecretVersion($"{abs}/secret"));
    }

    [Fact]
    public async Task Unknown_Secret_Does_Not_Echo_Path()
    {
        var ex = await Assert.ThrowsAsync<StatusMessageException>(() => _manager.GetSecretVersion("my-locker/unknown-secret"));
        Assert.DoesNotContain("unknown-secret", ex.Message);
    }

    #region SecretsVaultSecretValidator

    private Task<SecretValidationResult> ValidateAsync(string clientId, string secretPath, string credential)
        => new SecretsVaultSecretValidator(_manager).ValidateAsync(
            new[] { new Secret { Type = "SecretsVault-Secret", Value = secretPath } },
            new ParsedSecret { Id = clientId, Credential = credential, Type = "SharedSecret" });

    [Fact]
    public async Task Validator_Accepts_Own_Realm_Locker()
    {
        Assert.True((await ValidateAsync("client", "my-locker/mine", "my-value")).Success);
        Assert.True((await ValidateAsync("client@acme", "other-locker@acme/secret", "foreign-value")).Success);
    }

    [Theory]
    [InlineData("client@acme", "my-locker/mine", "my-value")]                       // realm client -> global locker
    [InlineData("client@evil", "other-locker@acme/secret", "foreign-value")]        // realm client -> foreign realm
    [InlineData("client", "other-locker@acme/secret", "foreign-value")]             // global client -> realm locker
    [InlineData("client", "my-locker/..\\other-locker@acme\\secret", "foreign-value")]
    public async Task Validator_Rejects_Foreign_Lockers_And_Traversal(string clientId, string path, string credential)
        => Assert.False((await ValidateAsync(clientId, path, credential)).Success);

    [Fact]
    public async Task Validator_Unknown_Secret_Is_Just_No_Match()
        => Assert.False((await ValidateAsync("client", "my-locker/removed", "x")).Success);

    #endregion
}
