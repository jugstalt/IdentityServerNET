using IdentityServerNET.Abstractions.DbContext;
using IdentityServerNET.Abstractions.Services;
using IdentityServerNET.Extensions;
using IdentityServerNET.Models;
using IdentityServerNET.Models.UserInteraction;
using IdentityServerNET.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace IdentityServerNET.Host.Tests;

/// <summary>
/// Security finding H6 - deployment safety:
/// seeding is controlled by IdentityServer:Migrations:Enabled (default: Development only),
/// Development on a non-local PublicOrigin is warned about, and a generated admin password
/// (printed to the log) must be changed at first login.
/// </summary>
public class DeploymentSafetyTests
{
    private static IConfiguration Config(params (string Key, string? Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    #region Migrations:Enabled

    [Theory]
    [InlineData(null, true, true)]      // unset => previous behavior: Development seeds
    [InlineData(null, false, false)]    // unset => Production does not seed
    [InlineData("true", false, true)]   // opt-in in Production
    [InlineData("True", false, true)]
    [InlineData("false", true, false)]  // opt-out even in Development
    [InlineData("garbage", false, false)]
    [InlineData("garbage", true, true)]
    public void MigrationsEnabled_FollowsFlag_DefaultsToDevelopment(string? flag, bool isDevelopment, bool expected)
    {
        var config = Config((DeploymentSafetyExtensions.MigrationsEnabledKey, flag));

        Assert.Equal(expected, config.MigrationsEnabled(isDevelopment));
    }

    #endregion

    #region Development exposure warnings

    [Theory]
    [InlineData("http://localhost:8080", true)]
    [InlineData("https://LOCALHOST:44300", true)]
    [InlineData("https://auth.localhost", true)]
    [InlineData("http://127.0.0.1:5000", true)]
    [InlineData("http://[::1]:5000", true)]
    [InlineData("https://auth.example.com", false)]
    [InlineData("http://192.168.1.10:8080", false)]
    [InlineData("http://localhost.example.com", false)]
    [InlineData("not a uri", false)]
    public void PublicOriginIsLoopback(string publicOrigin, bool expected)
    {
        Assert.Equal(expected, Config(("IdentityServer:PublicOrigin", publicOrigin)).PublicOriginIsLoopback());
    }

    [Fact]
    public void NoWarnings_OutsideDevelopment()
    {
        var config = Config(
            ("IdentityServer:PublicOrigin", "https://auth.example.com"),
            ("IdentityServer:AdminUsername", "admin"));

        Assert.Empty(config.DevelopmentExposureWarnings(isDevelopment: false));
    }

    [Fact]
    public void NoWarnings_InDevelopment_OnLocalhost()
    {
        var config = Config(("IdentityServer:PublicOrigin", "https://localhost:44300"));

        Assert.Empty(config.DevelopmentExposureWarnings(isDevelopment: true));
    }

    [Fact]
    public void Warns_InDevelopment_OnPublicOrigin()
    {
        var config = Config(("IdentityServer:PublicOrigin", "https://auth.example.com"));

        var warning = Assert.Single(config.DevelopmentExposureWarnings(isDevelopment: true));
        Assert.Contains("Development", warning);
        Assert.Contains("auth.example.com", warning);
    }

    [Fact]
    public void Warns_WhenAdminUsernameReplacesRolePolicies()
    {
        var local = Config(
            ("IdentityServer:PublicOrigin", "https://localhost:44300"),
            ("IdentityServer:AdminUsername", "admin"));
        Assert.Contains(local.DevelopmentExposureWarnings(isDevelopment: true), w => w.Contains("AdminUsername"));

        var exposed = Config(
            ("IdentityServer:PublicOrigin", "https://auth.example.com"),
            ("IdentityServer:AdminUsername", "admin"));
        var warnings = exposed.DevelopmentExposureWarnings(isDevelopment: true);
        Assert.Equal(2, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("AdminUsername") && w.Contains("unsafe"));
    }

    #endregion

    #region Admin password / SetupService

    [Theory]
    [InlineData("migration-pw", "config-pw", "migration-pw")]
    [InlineData(null, "config-pw", "config-pw")]
    [InlineData("", "config-pw", "config-pw")]
    [InlineData("CHANGE-ME", "config-pw", "config-pw")]
    public void ResolveAdminPassword_UsesConfiguredValue(string? migration, string? config, string expected)
    {
        var password = SetupService.ResolveAdminPassword(migration!, config!, out var generated);

        Assert.Equal(expected, password);
        Assert.False(generated);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "  ")]
    [InlineData("CHANGE-ME", null)]
    [InlineData(null, "change-me")]
    public void ResolveAdminPassword_GeneratesRandom_WhenUnsetOrPlaceholder(string? migration, string? config)
    {
        var password = SetupService.ResolveAdminPassword(migration!, config!, out var generated);

        Assert.True(generated);
        Assert.Equal(16, password.Length);
        Assert.NotEqual("CHANGE-ME", password, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Setup_GeneratedAdminPassword_MustBeChanged()
    {
        var userDb = new FakeUserDb();

        _ = new SetupService(Config(), null!, userDb, new FakePasswordHasher());

        Assert.NotNull(userDb.Created);
        Assert.Equal(FakeUserDb.AdminLogin, userDb.Created!.UserName);
        Assert.True(userDb.Created.MustChangePassword);
    }

    [Fact]
    public void Setup_ConfiguredAdminPassword_IsNotForcedToChange()
    {
        var userDb = new FakeUserDb();

        _ = new SetupService(
            Config(("IdentityServer:Migrations:AdminPassword", "Configured-Passw0rd!")),
            null!, userDb, new FakePasswordHasher());

        Assert.NotNull(userDb.Created);
        Assert.Equal("hashed:Configured-Passw0rd!", userDb.Created!.PasswordHash);
        Assert.False(userDb.Created.MustChangePassword);
    }

    [Fact]
    public void Setup_PlaceholderAdminPassword_IsReplacedAndMustBeChanged()
    {
        var userDb = new FakeUserDb();

        _ = new SetupService(
            Config(("IdentityServer:Migrations:AdminPassword", "CHANGE-ME")),
            null!, userDb, new FakePasswordHasher());

        Assert.NotNull(userDb.Created);
        Assert.NotEqual("hashed:CHANGE-ME", userDb.Created!.PasswordHash);
        Assert.True(userDb.Created.MustChangePassword);
    }

    private sealed class FakeUserDb : IUserDbContext
    {
        public const string AdminLogin = "admin@identityserver.net";

        public ApplicationUser? Created { get; private set; }
        public string DefaultAdminLogin => AdminLogin;
        public UserDbContextConfiguration ContextConfiguration => new();
        public Task<IdentityResult> CreateAsync(ApplicationUser user, CancellationToken cancellationToken) { Created = user; return Task.FromResult(IdentityResult.Success); }
        public Task<IdentityResult> DeleteAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);
        public Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken) => Task.FromResult(Created);
        public Task<ApplicationUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken) => Task.FromResult<ApplicationUser?>(null);
        public Task<IdentityResult> UpdateAsync(ApplicationUser user, CancellationToken cancellationToken) => Task.FromResult(IdentityResult.Success);
        public Task<T> UpdatePropertyAsync<T>(ApplicationUser user, string applicationUserProperty, T propertyValue, CancellationToken cancellation) => Task.FromResult(propertyValue);
        public Task UpdatePropertyByEditorInfoAsync(ApplicationUser user, EditorInfo dbPropertyInfo, object propertyValue, CancellationToken cancellation) => Task.CompletedTask;
    }

    private sealed class FakePasswordHasher : IPasswordHasher<ApplicationUser>
    {
        public string HashPassword(ApplicationUser user, string password) => "hashed:" + password;
        public PasswordVerificationResult VerifyHashedPassword(ApplicationUser user, string hashedPassword, string providedPassword)
            => PasswordVerificationResult.Success;
    }

    #endregion
}

/// <summary>
/// The host (pinned to Development by <see cref="HostApplicationFactory"/>, no
/// IdentityServer:Migrations:Enabled set) keeps seeding by default.
/// </summary>
[Collection(HostTestCollection.Name)]
public class DeploymentSafetyHostTests
{
    private readonly HostApplicationFactory _factory;

    public DeploymentSafetyHostTests(HostApplicationFactory factory) => _factory = factory;

    [Fact]
    public void Development_WithoutFlag_RegistersSeeding()
    {
        Assert.NotNull(_factory.Services.GetService<DevMigrationService>());
    }
}
