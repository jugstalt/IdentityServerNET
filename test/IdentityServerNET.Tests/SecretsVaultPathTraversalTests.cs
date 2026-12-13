using IdentityServerNET.Abstractions.Services;
using IdentityServerNET.Exceptions;
using IdentityServerNET.Models;
using IdentityServerNET.Models.Extensions;
using IdentityServerNET.Services.DbContext;
using Microsoft.Extensions.Options;
using System.IO;
using Xunit;

namespace IdentityServerNET.Tests;

/// <summary>
/// H4: locker/secret names of the secrets vault are path segments in the FileBlob store. These
/// tests pin the name whitelist and that no traversal payload can escape a locker directory
/// (on Windows "\" is a path separator, too).
/// </summary>
public class SecretsVaultPathTraversalTests
{
    public static TheoryData<string> TraversalNames => new()
    {
        "..",
        ".",
        "..\\other",
        "../other",
        "a/../b",
        "a\\..\\b",
        "x..y",
        ".hidden",
        "trailing.",
        "C:\\Windows",
        "C:",
        "/etc/passwd",
        "\\\\server\\share",
        "name:stream",
        "name\n",
        "name\0",
        "na me",
        "",
        " ",
    };

    #region SecretsVaultNames

    [Theory]
    [InlineData("my-locker")]
    [InlineData("My_Locker.v2")]
    [InlineData("abc")]
    [InlineData("my-locker@acme")]
    [InlineData("my-locker@acme-2")]
    public void IsValidLockerName_Accepts_Legit_Names(string name)
        => Assert.True(SecretsVaultNames.IsValidLockerName(name));

    [Theory]
    [MemberData(nameof(TraversalNames))]
    [InlineData("locker@")]
    [InlineData("@acme")]
    [InlineData("locker@a@b")]
    [InlineData("locker@Acme")]       // realm slug is lowercase only
    [InlineData("locker@ac.me")]      // e-mail shaped, not a realm
    [InlineData("locker@..")]
    [InlineData("..@acme")]
    [InlineData("..\\x@acme")]
    public void IsValidLockerName_Rejects_Malicious_Names(string name)
        => Assert.False(SecretsVaultNames.IsValidLockerName(name));

    [Theory]
    [MemberData(nameof(TraversalNames))]
    [InlineData("secret@acme")]       // secrets carry no realm suffix
    public void IsValidSecretName_Rejects_Malicious_Names(string name)
        => Assert.False(SecretsVaultNames.IsValidSecretName(name));

    [Fact]
    public void IsValidLockerName_Rejects_Too_Long_Names()
        => Assert.False(SecretsVaultNames.IsValidLockerName(new string('a', SecretsVaultNames.MaxNameLength + 1)));

    [Theory]
    [InlineData("locker/secret", "locker", "secret", null)]
    [InlineData("locker@acme/secret/638000000000000000", "locker@acme", "secret", 638000000000000000L)]
    public void TryParsePath_Parses_Valid_Paths(string path, string locker, string secret, long? version)
    {
        Assert.True(SecretsVaultNames.TryParsePath(path, out var l, out var s, out var v));
        Assert.Equal(locker, l);
        Assert.Equal(secret, s);
        Assert.Equal(version, v);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("locker")]
    [InlineData("locker/")]
    [InlineData("/secret")]
    [InlineData("locker/secret/1/2")]
    [InlineData("my-locker/..\\other-locker\\secret")]   // the H4 payload
    [InlineData("my-locker/..\\..\\outside")]
    [InlineData("my-locker/../other-locker/secret")]
    [InlineData("../other-locker/secret")]
    [InlineData("..\\other-locker/secret")]
    [InlineData("my-locker/secret/..\\..\\x")]
    [InlineData("my-locker/secret/-1")]
    [InlineData("my-locker/secret/+1")]
    [InlineData("my-locker/secret/ 1")]
    [InlineData("my-locker/secret/1 ")]
    [InlineData("my-locker/C:\\Windows\\win.ini")]
    [InlineData("C:\\vault\\other-locker/secret")]
    public void TryParsePath_Rejects_Invalid_Paths(string? path)
        => Assert.False(SecretsVaultNames.TryParsePath(path, out _, out _, out _));

    [Theory]
    [InlineData("locker", "client", true)]
    [InlineData("locker@acme", "client@acme", true)]
    [InlineData("locker", "client@acme", false)]          // realm client -> global locker
    [InlineData("locker@other", "client@acme", false)]    // realm client -> foreign realm
    [InlineData("locker@acme", "client", false)]          // global client -> realm locker
    [InlineData("..\\locker", "client", false)]
    public void IsLockerAccessibleForClient(string locker, string clientId, bool expected)
        => Assert.Equal(expected, SecretsVaultNames.IsLockerAccessibleForClient(locker, clientId));

    #endregion

    #region FileBlobSecretsVaultDb

    private static FileBlobSecretsVaultDb CreateStore(string root)
        => new(Options.Create(new SecretsVaultDbContextConfiguration { ConnectionString = root }));

    private static async Task<FileBlobSecretsVaultDb> CreateStoreWithSecretAsync(string root)
    {
        var store = CreateStore(root);

        await store.CreateLockerAsync(new SecretsLocker { Name = "my-locker" }, default);
        await store.CreateLockerAsync(new SecretsLocker { Name = "other-locker@acme" }, default);
        await store.CreateVaultSecretAsync("other-locker@acme", new VaultSecret { Name = "secret" }, default);
        await store.CreateVaultSecretVersionAsync("other-locker@acme", "secret",
            new VaultSecretVersion { VersionTimeStamp = 1, Secret = "top-secret" }, default);

        return store;
    }

    [Fact]
    public async Task Store_Roundtrip_Works_For_Legit_Names()
    {
        using var tmp = new TempDirectory();
        var store = await CreateStoreWithSecretAsync(Path.Combine(tmp.Path, "vault"));

        var version = await store.GetSecretVersionAsync("other-locker@acme", "secret", 1, default);
        Assert.Equal("top-secret", version.Secret);

        var versions = await store.GetVaultSecretVersionsAsync("other-locker@acme", "secret", default);
        Assert.Single(versions);
    }

    [Theory]
    [InlineData("..\\other-locker@acme", "secret")]
    [InlineData("my-locker\\..\\other-locker@acme", "secret")]
    [InlineData("my-locker/../other-locker@acme", "secret")]
    [InlineData("my-locker", "..\\other-locker@acme\\secret")]
    [InlineData("my-locker", "../other-locker@acme/secret")]
    [InlineData("my-locker", "..")]
    [InlineData("..", "vault\\other-locker@acme\\secret")]
    public async Task Store_Read_Rejects_Traversal(string locker, string secret)
    {
        using var tmp = new TempDirectory();
        var store = await CreateStoreWithSecretAsync(Path.Combine(tmp.Path, "vault"));

        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.GetVaultSecretVersionsAsync(locker, secret, default));
        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.GetSecretVersionAsync(locker, secret, 1, default));
        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.RemoveVaultSecretAsync(locker, secret, default));
        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.RemoveVaultSecretVersionAsync(locker, secret, 1, default));

        // still there
        Assert.Equal("top-secret", (await store.GetSecretVersionAsync("other-locker@acme", "secret", 1, default)).Secret);
    }

    [Fact]
    public async Task Store_Rejects_Absolute_Paths()
    {
        using var tmp = new TempDirectory();
        var store = await CreateStoreWithSecretAsync(Path.Combine(tmp.Path, "vault"));
        var absoluteLocker = Path.Combine(tmp.Path, "vault", "other-locker@acme");

        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.GetVaultSecretsAsync(absoluteLocker, default));
        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.GetVaultSecretVersionsAsync(absoluteLocker, "secret", default));
        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.RemoveLockerAsync(absoluteLocker, default));
    }

    [Theory]
    [MemberData(nameof(TraversalNames))]
    public async Task Store_Create_Rejects_Malicious_Names(string name)
    {
        using var tmp = new TempDirectory();
        var vault = Path.Combine(tmp.Path, "vault");
        var store = await CreateStoreWithSecretAsync(vault);

        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.CreateLockerAsync(new SecretsLocker { Name = name }, default));
        await Assert.ThrowsAsync<StatusMessageException>(
            () => store.CreateVaultSecretAsync("my-locker", new VaultSecret { Name = name }, default));

        // nothing was created outside the vault root
        Assert.Equal(new[] { "vault" }, Directory.GetFileSystemEntries(tmp.Path).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Store_Remove_Locker_Cannot_Delete_Root_Or_Outside()
    {
        using var tmp = new TempDirectory();
        var vault = Path.Combine(tmp.Path, "vault");
        var store = await CreateStoreWithSecretAsync(vault);

        await Assert.ThrowsAsync<StatusMessageException>(() => store.RemoveLockerAsync("..", default));
        await Assert.ThrowsAsync<StatusMessageException>(() => store.RemoveLockerAsync(".", default));
        await Assert.ThrowsAsync<StatusMessageException>(() => store.RemoveLockerAsync("", default));

        Assert.True(Directory.Exists(vault));
        Assert.True(Directory.Exists(Path.Combine(vault, "other-locker@acme")));
    }

    #endregion
}
