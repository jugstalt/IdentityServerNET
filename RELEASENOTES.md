# Release Notes

Highlights and upgrade instructions per release. The complete list of changes is in
[CHANGELOG.md](CHANGELOG.md).

---

## 7.26.5002 - v7 security release

> **The update works without configuration changes.** Existing installations run in the security
> mode `Compatible`, which keeps them working - also behind a reverse proxy or ingress controller.
> After the update, open **Admin → Security Check**: it lists the settings that should be tightened.
> Step-by-step guide:
> [Upgrading to the v7 security release](docs/rst/en/source/getting-started/upgrade-security-release.rst)
> ([Deutsch](docs/rst/de/source/getting-started/upgrade-security-release.rst)).

### What's in it

This release is the result of a security audit of the v7 line and fixes vulnerabilities of critical
and high severity. **All installations should update.** Details are withheld to give operators time
to update; the affected areas are listed in [CHANGELOG.md](CHANGELOG.md).

Further improvements: registration no longer reveals whether an e-mail address is already
registered, account e-mails are rate limited, and the Content Security Policy blocks inline scripts.

### Security mode

`IdentityServer:Security:Mode` decides what happens when security-relevant settings are missing:

| Missing setting | `Compatible` (default) | `Strict` |
|---|---|---|
| `ForwardedHeaders:KnownProxies` / `KnownNetworks` | trusted: loopback and private networks | trusted: loopback only |
| `AllowedHosts` | unknown hosts are reported | unknown hosts get `400` |
| `IssuerUri` | derived from the request | `PublicOrigin` |

New installations from the `dist`/`deploy` templates use `Strict`.

### Changes in every mode

- Signing API: requires the scope `signing-api` (clients) or the role
  `identityserver-signing-administrator` (users); reserved claims are rejected; maximum lifetime 24 h;
  tokens are typed `custom+jwt`.
- Secrets Vault and Signing API accept only access tokens (`typ=at+jwt`).
- Locked-out users and users who must change their password get no tokens.
- DataTransfer needs per-area admin roles; exports exclude credentials by default.
- Inline JavaScript in custom views is blocked by the CSP
  (`IdentityServer:Security:AllowInlineScripts=true` allows it temporarily).
- `IdentityServer:AddXForwardedProtoMiddleware` is ignored.

### Recommended after the update

- **Renew the signing certificate.** Tokens issued by older versions stay valid until they expire;
  a new certificate invalidates them (all sessions and tokens expire once).
- Work through **Admin → Security Check** (trusted proxies, `AllowedHosts`, `IssuerUri`,
  `PublicOrigin`), then set `IdentityServer:Security:Mode=Strict`.

---

## 7.26.5001

- Runs on **.NET 11**.
- Captcha works in chiseled container images (no fontconfig required).
- Dev container image ships with an HTTPS certificate generated at build time.
