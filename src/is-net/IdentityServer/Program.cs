#nullable enable

using IdentityServer;
using IdentityServer.Net.Extensions.DependencyInjection;
using IdentityServer.RateLimiting;
using IdentityServer4.Configuration;
using IdentityServer4.Services;
using IdentityServer4.Validation;
using IdentityServerNET;
using IdentityServerNET.Authorization;
using IdentityServerNET.Abstractions.UI;
using IdentityServerNET.Extensions;
using IdentityServerNET.Extensions.DependencyInjection;
using IdentityServerNET.Models;
using IdentityServerNET.Services;
using IdentityServerNET.Services.SecretsVault;
using IdentityServerNET.Services.Signing;
using IdentityServerNET.Services.UI;
using IdentityServerNET.Services.Validators;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Sinks.SystemConsole.Themes;
using System;
using System.IO;
using System.Linq;
using System.Threading.RateLimiting;
using System.Threading.Tasks;

#region Serilog

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Debug()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("System", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.AspNetCore.Authentication", LogEventLevel.Information)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level}] {SourceContext}{NewLine}{Message:lj}{NewLine}{Exception}{NewLine}", theme: AnsiConsoleTheme.Literate)
    .CreateLogger();

#endregion

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Host.UseSerilog();

#region Custom App config

var customAppConfig =
    args.FirstOrDefault(arg => arg.StartsWith("--customAppSettings="))?.Split('=')[1]
    ?? Environment.GetEnvironmentVariable("IDENTITY_SERVER_CUSTOM_APPSETTINGS");

if (!string.IsNullOrEmpty(customAppConfig))
{
    string customAppConfigFile = $"appsettings.{customAppConfig}.json";
    Log.Logger.Information($"Using custom app config file: {customAppConfigFile} ({(System.IO.File.Exists(customAppConfigFile) ? "exits" : "not exist")})");
    builder.Configuration.AddJsonFile(customAppConfigFile, optional: true, reloadOnChange: false);
}

#endregion

#region _config/...json File

var settingsPrefix = Environment.GetEnvironmentVariable("IDENTITY_SERVER_SETTINGS_PREFIX");

if (string.IsNullOrEmpty(settingsPrefix))
{
    settingsPrefix = "default";
}

var configFile = $"_config/{settingsPrefix}.identityserver.net.json";
Log.Logger.Information($"Using config file: {configFile} ({(System.IO.File.Exists(configFile) ? "exits" : "not exist")})");
builder.Configuration.AddJsonFile(configFile,
                                  optional: true,
                                  reloadOnChange: false);

#endregion

builder.Configuration.ApplyConstants();

#region Data Protection

builder.Services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration.DataProtectionKeysPath()))
                .SetApplicationName("IdentityServer")
                .SetDefaultKeyLifetime(TimeSpan.FromDays(30));
                //.ProtectKeysWithCertificate("thumbprint")  // todo
                ;

#endregion

builder.Services
    .AddDefaultIdentity<ApplicationUser>(options =>
                    options.SignIn.RequireConfirmedAccount = true
        )
    .AddRoles<ApplicationRole>()
    .AddDefaultTokenProviders();

if (builder.Configuration.AllowPasskeyPasswordless() || builder.Configuration.AllowPasskeySecondFactor())
{
    builder.Services.Configure<IdentityPasskeyOptions>(options =>
    {
        var configuredDomain = builder.Configuration.PasskeyServerDomain();
        if (!string.IsNullOrEmpty(configuredDomain))
            options.ServerDomain = configuredDomain;

        // WebAuthn spec: only the origin's hostname (no scheme, no port) must match the RP ID.
        // The browser always sends scheme+host+port (e.g. "https://localhost:44300"),
        // so we must not compare the full origin string.
        // Fallback when no explicit ServerDomain is configured: the host of IdentityServer:PublicOrigin.
        // The request's Host header is attacker-influenced (and behind a proxy not necessarily the
        // public name), so it is only used as a last resort - with a warning.
        var publicOriginHost = Uri.TryCreate(builder.Configuration["IdentityServer:PublicOrigin"], UriKind.Absolute, out var passkeyPublicOrigin)
            ? passkeyPublicOrigin.Host
            : null;

        options.ValidateOrigin = ctx =>
        {
            if (!Uri.TryCreate(ctx.Origin, UriKind.Absolute, out var originUri))
                return ValueTask.FromResult(false);

            // e.g. "localhost" from "https://localhost:44300"
            var originHost = originUri.Host;

            // Use the configured RP ID; fall back to the PublicOrigin host, then (warned) to the request host.
            var rpId = options.ServerDomain;
            if (string.IsNullOrEmpty(rpId))
                rpId = publicOriginHost;
            if (string.IsNullOrEmpty(rpId))
            {
                rpId = ctx.HttpContext.Request.Host.Host;
                ctx.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("IdentityServer.Passkey")
                    .LogWarning("Neither identityserver:Login:Passkey:ServerDomain nor IdentityServer:PublicOrigin is configured - validating the passkey origin against the request host '{Host}'. Configure one of them.", rpId);
            }

            return ValueTask.FromResult(
                string.Equals(originHost, rpId, StringComparison.OrdinalIgnoreCase));
        };
    });
}

builder.Services.AddAuthorization(options =>
{
    if (builder.Environment.IsDevelopment() && !String.IsNullOrWhiteSpace(builder.Configuration["IdentityServer:AdminUsername"]))
    {
        ApplicationUserExtensions.SetAdministratorUserName(builder.Environment, builder.Configuration);

        options.AddPolicy("admin-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-user-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-role-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-resource-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-client-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-secretsvault-policy",
           policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-signing-ui-policy",
           policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-createcerts-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-realm-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
        options.AddPolicy("admin-botdetection-policy",
            policy => policy.RequireUserName(builder.Configuration["IdentityServer:AdminUsername"]!));
    }
    else
    {
        // Realm-delegatable capabilities: satisfied by the global role (system admin) or by the
        // role@realm variant (realm admin). The data is scoped to the same realm by the DbContext
        // decorators / IRealmUserScope.
        options.AddPolicy("admin-policy",
            policy => policy.AddRequirements(new RealmAdminRequirement(
                                         KnownRoles.UserAdministrator,
                                         KnownRoles.RoleAdministrator,
                                         KnownRoles.ResourceAdministrator,
                                         KnownRoles.ClientAdministrator)));
        options.AddPolicy("admin-user-policy",
            policy => policy.AddRequirements(new RealmAdminRequirement(KnownRoles.UserAdministrator)));
        options.AddPolicy("admin-role-policy",
            policy => policy.AddRequirements(new RealmAdminRequirement(KnownRoles.RoleAdministrator)));
        options.AddPolicy("admin-resource-policy",
            policy => policy.AddRequirements(new RealmAdminRequirement(KnownRoles.ResourceAdministrator)));
        options.AddPolicy("admin-client-policy",
            policy => policy.AddRequirements(new RealmAdminRequirement(KnownRoles.ClientAdministrator)));
        options.AddPolicy("admin-secretsvault-policy",
            policy => policy.AddRequirements(new RealmAdminRequirement(KnownRoles.SecretsVaultAdministrator)));

        // Reuses the user-administrator role rather than introducing a new one - clearing a suspicious
        // user/IP is a login-security action in the same spirit as the rest of user administration.
        options.AddPolicy("admin-botdetection-policy",
            policy => policy.AddRequirements(new RealmAdminRequirement(KnownRoles.UserAdministrator)));

        // System-level capabilities (signing keys, certificate creation) are never realm-delegated:
        // only the holder of the global role (the system admin) passes. Realm admins hold only
        // role@realm variants, so RequireRole(<global>) excludes them by design.
        options.AddPolicy("admin-signing-ui-policy",
           policy => policy.RequireRole(KnownRoles.SigningAdministrator));
        options.AddPolicy("admin-createcerts-policy",
            policy => policy.RequireRole(KnownRoles.ClientAdministrator));

        // Realm management — system admin only (realm admins never hold the realm-administrator role).
        options.AddPolicy("admin-realm-policy",
            policy => policy.RequireRole(KnownRoles.RealmAdministrator));
    }

    // Signing API (POST /api/signing): bearer clients as before; cookie callers only with the global
    // signing-administrator role (or the Development admin user), never when the signing UI is denied.
    // Security finding C1 - previously any logged-in user could mint tokens with the IdP signing key.
    var signingApiDenyCookie = builder.Configuration.DenySigningUI();
    var signingApiDevAdmin = builder.Environment.IsDevelopment() ? builder.Configuration["IdentityServer:AdminUsername"] : null;
    options.AddPolicy(IdentityServerNET.Authorization.SigningApiAuthorization.PolicyName,
        policy => policy.RequireAssertion(ctx =>
            IdentityServerNET.Authorization.SigningApiAuthorization.IsAuthorized(ctx.User, signingApiDenyCookie, signingApiDevAdmin)));

    // Never-satisfiable policy for configuration-disabled UI areas (Deny*).
    options.AddForbiddenPolicy();
});

// Realm-aware authorization: resolves role@realm against the caller's current realm.
builder.Services.AddTransient<Microsoft.AspNetCore.Authorization.IAuthorizationHandler,
    IdentityServerNET.Authorization.RealmAdminAuthorizationHandler>();

// Only relax HTTPS metadata validation when PublicOrigin genuinely isn't HTTPS (local dev, or a
// deliberately-insecure deployment) - a plain "false" here would silently weaken every production
// deployment with a real HTTPS PublicOrigin for no functional benefit.
var publicOriginIsHttp = builder.Configuration.PublicOriginIsHttp();

builder.Services.AddAuthentication("Bearer")
    .AddJwtBearer("Bearer-Secrets", options =>
    {
        options.Authority = builder.Configuration["IdentityServer:PublicOrigin"];
        options.RequireHttpsMetadata = !publicOriginIsHttp;

        options.Audience = "secrets-vault";

        // Only genuine access tokens (typ=at+jwt, client_id) - never custom Signing-API tokens (C1).
        IdentityServerNET.Authorization.AccessTokenOnlyBearer.Configure(options);
    })
    .AddJwtBearer("Bearer-Signing", options =>
    {
        options.Authority = builder.Configuration["IdentityServer:PublicOrigin"];
        options.RequireHttpsMetadata = !publicOriginIsHttp;

        options.Audience = "signing-api";

        // Only genuine access tokens (typ=at+jwt, client_id) - never custom Signing-API tokens (C1).
        IdentityServerNET.Authorization.AccessTokenOnlyBearer.Configure(options);
    });

#region Rate limiting for /connect/token

// The interactive login page has its own bot-detection/CAPTCHA (LoginBotDetection), but the OAuth
// token endpoint is a separate attack surface (password grant, client_credentials) that bypasses it
// entirely. Scoped to just this path via a no-op limiter for everything else, so it doesn't affect
// any other endpoint.
var tokenEndpointPermitLimit = builder.Configuration.GetValue<int?>("IdentityServer:RateLimiting:TokenEndpoint:PermitLimit") ?? 30;
var tokenEndpointWindow = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("IdentityServer:RateLimiting:TokenEndpoint:WindowSeconds") ?? 60);

// Anonymous account endpoints that send mails (register, external-login confirmation, forgot
// password): registration answers uniformly and mails the address owner instead, so these must not
// become a mail cannon.
var accountMailPermitLimit = builder.Configuration.GetValue<int?>("IdentityServer:RateLimiting:AccountMail:PermitLimit") ?? 10;
var accountMailWindow = TimeSpan.FromSeconds(builder.Configuration.GetValue<int?>("IdentityServer:RateLimiting:AccountMail:WindowSeconds") ?? 600);

builder.Services.AddRateLimiter(options =>
{
    options.OnRejected = (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        return ValueTask.CompletedTask;
    };

    options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
        TokenEndpointRateLimiterFactory.Create("/connect/token", tokenEndpointPermitLimit, tokenEndpointWindow),
        AccountMailRateLimiterFactory.Create(accountMailPermitLimit, accountMailWindow));
});

#endregion

builder.Services.AddMvc(mvcOptions =>
            {
                // Applies X-Content-Type-Options/X-Frame-Options/CSP/Referrer-Policy to every MVC
                // view and every Razor Page (Admin area, Identity account pages, ...) without
                // needing [SecurityHeaders] on each controller/page individually.
                mvcOptions.Filters.Add<SecurityHeadersAttribute>();
            })
            .AddRazorPagesOptions(options =>
            {
                // KnownPolicies.Forbidden => never satisfied => denies access for everyone.
                options.Conventions.AuthorizeAreaFolder("Admin", "/", "admin-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/users", builder.Configuration.DenyAdminUsers() ? KnownPolicies.Forbidden : "admin-user-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/roles", builder.Configuration.DenyAdminRoles() ? KnownPolicies.Forbidden : "admin-role-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/resources", builder.Configuration.DenyAdminResources() ? KnownPolicies.Forbidden : "admin-resource-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/clients", builder.Configuration.DenyAdminClients() ? KnownPolicies.Forbidden : "admin-client-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/secretsvault", builder.Configuration.DenyAdminSecretsVault() ? KnownPolicies.Forbidden : "admin-secretsvault-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/signing", builder.Configuration.DenySigningUI() ? KnownPolicies.Forbidden : "admin-signing-ui-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/certificates", builder.Configuration.DenyAdminCreateCerts() ? KnownPolicies.Forbidden : "admin-createcerts-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/realms", "admin-realm-policy");
                options.Conventions.AuthorizeAreaFolder("Admin", "/botdetection", builder.Configuration.DenyAdminBotDetection() ? KnownPolicies.Forbidden : "admin-botdetection-policy");
                if (builder.Configuration.DenyManageAccount() == true)
                {
                    options.Conventions.AuthorizeAreaFolder("Identity", "/Account/Manage", KnownPolicies.Forbidden);
                }

                options.Conventions.AuthorizePage("/Account/Login");
                options.Conventions.AuthorizeAreaPage("/Account/Login", "/Account/Login");
            });

builder.Services.AddControllersWithViews().AddNewtonsoftJson();
builder.Services.AddRazorPages()
    .AddRazorPagesOptions(options =>
    {
        //options.Conventions.AuthorizeAreaFolder("Identity", "/Account/Manage");
    });

// Antiforgery cookie must match the same HttpOnly/SameSite/Secure posture as the auth cookie
// (ConfigureIdentityServerApplicationCookie below) rather than relying on ASP.NET Core's current
// implicit defaults (which already match these values today, but a future framework default change
// must not be able to silently weaken it).
builder.Services.AddAntiforgery(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    // 'SameAsRequest' (AntiforgeryOptions' own default is 'None', which never marks the cookie
    // Secure). Deliberately NOT 'Always' even for an HTTPS PublicOrigin: unlike the auth cookie,
    // antiforgery throws on every non-HTTPS request when the policy is 'Always' - which would turn
    // every form into a 500 behind a TLS-terminating proxy that does not forward X-Forwarded-Proto.
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

builder.Services.AddTransient<SecretsVaultManager>();

// Overrides IdentityServer4's default ICorsPolicyService (which would otherwise silently never
// enforce a client's AllowedCorsOrigins - see DynamicCorsPolicyService). Must be registered before
// AddIdentityServer() below, whose internal TryAddTransient<ICorsPolicyService, ...>() is then a no-op.
builder.Services.AddTransient<IdentityServer4.Services.ICorsPolicyService, DynamicCorsPolicyService>();

var identityServerBuilder = builder.Services.AddIdentityServer(options =>
{
    options.Events.RaiseErrorEvents = true;
    options.Events.RaiseInformationEvents = true;
    options.Events.RaiseFailureEvents = true;
    options.Events.RaiseSuccessEvents = true;
    options.UserInteraction.LoginUrl = "/Account/Login";
    options.UserInteraction.LogoutUrl = "/Account/Logout";
    options.Authentication = new AuthenticationOptions()
    {
        CookieLifetime = TimeSpan.FromHours(10), // ID server cookie timeout set to 10 hours
        CookieSlidingExpiration = true,
    };

    if (builder.Configuration["IdentityServer:Endpoints:EnablePushedAuthorization"] is string parEnabled)
        options.Endpoints.EnablePushedAuthorizationEndpoint = !parEnabled.Equals("false", StringComparison.OrdinalIgnoreCase);

    // use ForwaredHeaders: https://github.com/IdentityServer/IdentityServer4/issues/4631
    //if (!String.IsNullOrEmpty(Configuration["IdentityServer:PublicOrigin"]))
    //{
    //    options.PublicOrigin = Configuration["IdentityServer:PublicOrigin"];
    //}
})
    // Add Jwt Client Assertation (get token from certificate)
    .AddSecretParser<JwtBearerClientAssertionSecretParser>()
    .AddSecretValidator<PrivateKeyJwtSecretValidator>()   // Requires IReplayCache
    .AddSecretValidator<SecretsVaultSecretValidator>()
    // Add Identity
    .AddAspNetIdentity<ApplicationUser>()
    // Override the default profile service with our realm-aware implementation.
    // Must come after AddAspNetIdentity so it wins the IProfileService registration.
    .AddProfileService<IdentityServerNET.Services.ProfileService>()
    // Add Strores
    .AddResourceStore<ResourceStore>()
    .AddClientStore<ClientStore>()
    .AddExternalIdentityProviders(builder.Configuration);

builder.Services.AddTransient<IReplayCache, DefaultReplayCache>();
builder.Services.AddTransient<IAuthorizationContextService, AuthorizationContextService>();

// IdentityServer:Security:Mode (Compatible = default, Strict) decides the fallbacks for missing
// settings: X-Forwarded-* from trusted proxies only (Compatible: loopback + private networks,
// Strict: loopback), IssuerUri (Compatible: request derived unless IdentityServer:IssuerUri is set,
// Strict: PublicOrigin) and host filtering (Compatible: report-only unless AllowedHosts is set).
builder.Configuration.ValidateSecurityMode();
builder.Services.AddIdentityServerForwardedHeaders();
builder.Services.AddSingleton<IdentityServerNET.Services.Security.SecurityObservations>();
builder.Services.AddTransient<IdentityServerNET.Services.Security.SecurityCheckService>();

builder.Services.AddSingleton<IEventSink, EventSinkProxy>();
builder.Services.AddIdentityEventSink<LoggingIdentityEventSink>();

builder.Services.ConfigureIdentityServerApplicationCookie(builder.Configuration);

builder.Services.AddCryptoServices(builder.Configuration);

identityServerBuilder.AddSigningCredentialsFromCertificateStorage(builder.Configuration);

builder.Services
            .AddTransient<IEmailSender, EmailSenderProxy>()
            .AddScoped<CustomTokenService>()
            .AddTransient<SetupService>()
            .AddTransient<IRealmProvisioningService, RealmProvisioningService>()
            .AddColorSchemeService();

builder.Services
    .AddUserStore()
    .AddRoleStore()
    .AddServicesFromConfiguration(builder.Configuration)
    .ConfigureCustomStartup(builder.Configuration, identityServerBuilder)
    .AddFallbackServices(builder.Configuration);

// Seeding from IdentityServer:Migrations is opt-in via IdentityServer:Migrations:Enabled and no
// longer requires running in Development (security finding H6). Unset => Development only.
if (builder.Configuration.MigrationsEnabled(builder.Environment.IsDevelopment()))
{
    Log.Logger.Information("Seeding (IdentityServer:Migrations) enabled");
    builder.Services.AddTransient<DevMigrationService>();
}

foreach (var deploymentWarning in builder.Configuration.DevelopmentExposureWarnings(builder.Environment.IsDevelopment()))
{
    Log.Logger.Warning(deploymentWarning);
}

var app = builder.Build();

using (var securityCheckScope = app.Services.CreateScope())
{
    securityCheckScope.ServiceProvider.GetRequiredService<IdentityServerNET.Services.Security.SecurityCheckService>()
        .LogStartupFindings(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("IdentityServerNET.SecurityCheck"));
}

// Must run first: everything after it (HSTS/HttpsRedirection, rate limiting, bot detection,
// IdentityServer endpoints) has to see the client IP/scheme/host as forwarded by a *trusted* proxy.
app.UseMiddleware<IdentityServer.Net.Middleware.ForwardedHeadersObserverMiddleware>();
app.UseForwardedHeaders();
app.UseMiddleware<IdentityServer.Net.Middleware.PublicOriginHostFilteringMiddleware>();

app.MapDefaultEndpoints();


var setupService = app.Services.GetService<SetupService>();
var userInterface = app.Services.GetService<IUserInterfaceService>();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    Microsoft.IdentityModel.Logging.IdentityModelEventSource.ShowPII = true;
}

#region UserInterface (Styling)

var uiCustomization = app.Services.GetRequiredService<UICustomizationService>();
uiCustomization.Initialize(userInterface?.OverrideCssContent ?? string.Empty);

#endregion

#region Optional Middleware

if (builder.Configuration["IdentityServer:AddXForwardedProtoMiddleware"] == "true")
{
    // The old middleware accepted X-Forwarded-Proto from any client. X-Forwarded-Proto is now
    // handled by UseForwardedHeaders() above - for trusted proxies only.
    Log.Logger.Warning("IdentityServer:AddXForwardedProtoMiddleware is obsolete and ignored. X-Forwarded-Proto is honoured for trusted proxies only - configure IdentityServer:ForwardedHeaders:KnownProxies / KnownNetworks.");
}

if (!app.Environment.IsDevelopment())
{
    // Tells the browser to remember to only ever contact this host over HTTPS, for future visits -
    // UseHttpsRedirection below only redirects the *current* request, it doesn't protect against a
    // stripped-to-HTTP first request or a misconfigured proxy on a later one. Skipped in Development
    // so a local self-signed cert doesn't get the browser to "remember" HTTPS-only for localhost.
    Log.Logger.Information("Using HSTS middleware");
    app.UseHsts();
}

if (builder.Configuration["IdentityServer:UseHttpsRedirection"] != "false")
{
    Log.Logger.Information("Using HttpsRedirection middleware");
    app.UseHttpsRedirection();
}

#endregion

app.UseRateLimiter();

app.UseIdentityServerAppBasePath();
app.UseMiddleware<IdentityServer.Net.Middleware.IssuerObserverMiddleware>();
app.UseStaticFiles();
app.UseRouting();

// Authenticate before IdentityServer so MustChangePasswordMiddleware can gate the interactive
// authorize endpoint (/connect/authorize[/callback]) - IdentityServer short-circuits /connect/*
// requests, so a gate registered after UseIdentityServer() never sees them. Running the
// authentication middleware more than once is fine (IdentityServer does it internally as well).
app.UseAuthentication();

// Force a password change before granting access to any other page or issuing an authorize
// response (one-time passwords)
app.UseMiddleware<IdentityServer.Net.Middleware.MustChangePasswordMiddleware>();

app.UseIdentityServer();

// uncomment, if you want to add MVC
app.UseAuthentication();
app.UseAuthorization();

// Resolve realm for authenticated users so layouts can apply realm-specific CSS
app.UseMiddleware<IdentityServer.Net.Middleware.UIRealmMiddleware>();

app.MapRazorPages();

// UI customization endpoints — global or realm-specific (?realm=name)
app.MapGet("/ui/overrides.css", async (
    string? realm,
    UICustomizationService svc,
    IdentityServerNET.Abstractions.DbContext.IRealmDbContext? realmDb,
    System.Threading.CancellationToken ct) =>
{
    if (realm is not null && realmDb is not null)
    {
        var realmModel = await realmDb.FindByNameAsync(realm, ct);
        return Results.Content(svc.GenerateRealmCss(realmModel?.Appearance, realm), "text/css");
    }
    return Results.Content(await svc.GetOverrideCssAsync(), "text/css");
}).AllowAnonymous();

app.MapGet("/ui/logo", async (
    string? realm,
    UICustomizationService svc,
    IdentityServerNET.Abstractions.DbContext.IRealmDbContext? realmDb,
    System.Threading.CancellationToken ct) =>
{
    if (realm is not null && realmDb is not null)
    {
        var realmModel = await realmDb.FindByNameAsync(realm, ct);
        var realmResult = svc.GetRealmLogo(realmModel?.Appearance);
        if (realmResult is not null)
            return IdentityServer.Net.Services.SafeImageResult.From(realmResult.Value.data);
        // Fall through to global logo
    }
    var result = await svc.GetLogoAsync();
    return IdentityServer.Net.Services.SafeImageResult.From(result?.data);
}).AllowAnonymous();

app.MapGet("/ui/background/{index:int}", async (
    int index,
    string? realm,
    UICustomizationService svc,
    IdentityServerNET.Abstractions.DbContext.IRealmDbContext? realmDb,
    System.Threading.CancellationToken ct) =>
{
    if (realm is not null && realmDb is not null)
    {
        var realmModel = await realmDb.FindByNameAsync(realm, ct);
        var realmResult = svc.GetRealmBackground(index, realmModel?.Appearance);
        if (realmResult is not null)
            return IdentityServer.Net.Services.SafeImageResult.From(realmResult.Value.data);
        // Fall through to global background
    }
    var result = await svc.GetBackgroundAsync(index);
    return IdentityServer.Net.Services.SafeImageResult.From(result?.data);
}).AllowAnonymous();

app.MapGet("/ui/client-logo/{clientId}", async (string clientId, IdentityServerNET.Abstractions.DbContext.IClientDbContext clientDb) =>
{
    var client = await clientDb.FindClientByIdAsync(clientId);
    if (client is null || !client.HasLogoImage) return Results.NotFound();
    byte[] logo;
    try { logo = Convert.FromBase64String(client.LogoBase64!); }
    catch (FormatException) { return Results.NotFound(); }
    // Content-Type from the image bytes only - the stored LogoMimeType is whatever the uploading
    // browser (or an import) claimed and must not be echoed back.
    return IdentityServer.Net.Services.SafeImageResult.From(logo);
}).AllowAnonymous();
//app.MapControllerRoute(
//        name: "login",
//        pattern: "Identity/Account/Login",
//        defaults: new { controller = "Account", action = "Login" }
//        );
app.MapControllerRoute(
        name: "default",
        pattern: "{controller=Home}/{action=Index}/{id?}"); ;

//app.UseEndpoints(endpoints =>
//{
//    endpoints.MapRazorPages();
//    endpoints.MapControllerRoute(
//        name: "login",
//        pattern: "Identity/Account/Login",
//        defaults: new { controller = "Account", action = "Login" }
//        );
//    endpoints.MapControllerRoute(
//        name: "default",
//        pattern: "{controller=Home}/{action=Index}/{id?}");

//});

app.Run();

// Exposes the implicitly-generated Program class so the integration-test project
// (IdentityServerNET.Host.Tests) can boot the real host in-memory via
// WebApplicationFactory<Program>. This declaration carries no behavior.
public partial class Program { }