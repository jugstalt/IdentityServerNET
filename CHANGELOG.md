# Changelog

All notable changes to IdentityServer.NET are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).
Versions follow the scheme `<major>.<yy>.<build>` (e.g. `7.26.5001`).
User-facing highlights and upgrade instructions for each release are in
[RELEASENOTES.md](RELEASENOTES.md).
A release is created by pushing a tag `v<version>` (e.g. `v7.26.5002`); the section `## [<version>]`
becomes its release notes.

## [7.26.5002] - unreleased

Security hardening based on an internal audit of the v7 line. **All installations should update.**
**Contains breaking changes** - read the
[upgrade guide](docs/rst/en/source/getting-started/upgrade-security-release.rst) before updating.

### Security

This release fixes vulnerabilities of critical and high severity in the following areas. Details are
withheld to give operators time to update.

- Payload signing API (`/api/signing`)
- Handling of reverse-proxy headers and of links in account e-mails
- Admin area (request validation and output encoding)
- Data transfer (import/export)
- Secrets Vault
- Token issuance for locked or restricted accounts
- Deployment templates and default settings
- Account registration and confirmation
- Cookies, Content Security Policy and image delivery

Affected: all versions up to and including `7.26.5001`.

**Recommendation:** update, apply the configuration changes from the upgrade guide, and follow its
recommendations after the update (including renewing the signing certificate).

### Added

- `IdentityServer:ForwardedHeaders` (`KnownProxies`, `KnownNetworks`, `ForwardLimit`, `TrustAllProxies`).
- `IdentityServer:AllowedHosts` - additional host names for the host filter (`*` disables it).
- `IdentityServer:IssuerUri` - explicit issuer, defaults to `PublicOrigin`.
- `IdentityServer:Signing:MaxLifetimeSeconds`.
- `IdentityServer:Migrations:Enabled` - seeding independent of the environment.
- Random one-time admin password (logged once, must be changed at first login) when
  `IdentityServer:Migrations:AdminPassword` is missing or `CHANGE-ME`.
- `IdentityServer:RateLimiting:AccountMail` (`PermitLimit`, `WindowSeconds`) - rate limit for
  registration, external-login confirmation and *forgot password* (default: 10 per IP in 10 minutes).
- Mail template `account-exists.html`, sent when someone registers with an existing address.
- Startup warnings for `Development` mode with a non-local `PublicOrigin`, `TrustAllProxies` and
  obsolete settings.
- Scope `signing-api` and role `identityserver-signing-administrator`.
- Documentation: upgrade guide, security headers / CSP page, `Signing` and `Migrations` configuration
  sections.

### Changed

- **Breaking:** behind a reverse proxy, `KnownProxies` / `KnownNetworks` must be configured.
- **Breaking:** with `PublicOrigin` set, requests for other host names get `400`; Kubernetes health
  probes must send a `Host` header (see `dist/kubernetes/deployment.yaml`).
- **Breaking:** the issuer is no longer derived from the request.
- **Breaking:** inline JavaScript in custom views is blocked by the CSP.
- **Breaking:** the Signing API requires the scope `signing-api` (clients) or the role
  `identityserver-signing-administrator` (users), rejects reserved claims, limits the lifetime and issues
  tokens of type `custom+jwt`.
- **Breaking:** DataTransfer requires per-area admin roles; exports exclude credentials by default.
- `dist` templates (Docker Compose, Kubernetes, Aspire) run as `Production` and enable seeding explicitly.
- Admin links that change state are sent as `POST` (`data-post-link`); inline scripts moved to
  `wwwroot/js`, validation scripts served locally.
- Build and release with NUKE (`./build.cmd`), versions from git tags `v*` (MinVer); NuGet packages,
  ZIP downloads and container images are published by a GitHub workflow.
- Container images moved to `ghcr.io/jugstalt/identityserver-net` and `ghcr.io/jugstalt/identityserver-net-dev`
  (chiseled base image); `identityserver-net-base` is no longer published, derive from `identityserver-net`.
- Docker Compose template moved to `deploy/docker` (`docker-compose.yml` + `.env.example`).
- ZIP downloads are named `identityserver_net_<version>_<runtime>.zip`.

### Removed

- `XForwardedProtoMiddleware`; the setting `IdentityServer:AddXForwardedProtoMiddleware` is ignored and
  logs a warning.
- Default admin passwords in the deployment templates.
- SVG as a format for uploaded logos and backgrounds.

### Fixed

- External-login registration did not send the confirmation e-mail when confirmation was required.
- Reverse-proxy keys in the `dist` templates (`IDENTITYSERVER__CONFIGURE__...`) had no effect.

## [7.26.5001]

### Changed

- Upgrade to .NET 11.
- Dev container image: HTTPS certificate generated at build time (valid for at least one year).
- Development configuration is no longer copied into images.

### Fixed

- Captcha rendering without fontconfig, so it works in chiseled container images.

## [7.26.2902] and earlier

See the [git history](https://github.com/jugstalt/identityserver.net/commits/v7).

[7.26.2902]: https://github.com/jugstalt/identityserver.net/releases/tag/7.26.2902
