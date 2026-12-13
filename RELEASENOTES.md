# Release Notes

Highlights and upgrade instructions per release. The complete list of changes is in
[CHANGELOG.md](CHANGELOG.md).

---

## Unreleased - v7 security release

> **Important:** This release contains breaking changes. If your server runs behind a reverse proxy,
> ingress controller or load balancer, **you must adjust the configuration** before updating.
> Step-by-step guide:
> [Upgrading to the v7 security release](docs/rst/en/source/getting-started/upgrade-security-release.rst)
> ([Deutsch](docs/rst/de/source/getting-started/upgrade-security-release.rst)).

### What's in it

This release is the result of a security audit of the v7 line and fixes vulnerabilities of critical
and high severity. **All installations should update.** Details are withheld to give operators time
to update; the affected areas are listed in [CHANGELOG.md](CHANGELOG.md).

Further improvements: registration no longer reveals whether an e-mail address is already
registered, account e-mails are rate limited, and the Content Security Policy blocks inline scripts.

### Who needs to act

| Deployment | Action |
|---|---|
| Kubernetes with ingress | Set `IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS`, add a `Host: localhost` header to the health probes, check `ALLOWEDHOSTS` and the issuer |
| Docker / Docker Compose behind a proxy | Set `KNOWNNETWORKS` to the Docker network, check `ALLOWEDHOSTS` and the issuer |
| IIS / Linux with a proxy on the same host | Usually nothing; check `PublicOrigin` and the issuer |
| Directly reachable, no proxy | Check `PublicOrigin` and the issuer |

Without `KNOWNNETWORKS` behind a proxy, all users share one rate limit and the discovery document
contains `http://` addresses. Without the probe header, Kubernetes keeps restarting the pods.

### Breaking changes at a glance

- Forwarded headers only from `KnownProxies` / `KnownNetworks` (default: loopback only).
- Requests for host names other than `PublicOrigin`, `localhost` and `AllowedHosts` get `400`.
- The issuer is `PublicOrigin` (or `IssuerUri`) and no longer derived from the request.
- Signing API: requires the scope `signing-api` (clients) or the role
  `identityserver-signing-administrator` (users); reserved claims are rejected; maximum lifetime 24 h;
  tokens are typed `custom+jwt`.
- Secrets Vault and Signing API accept only access tokens (`typ=at+jwt`).
- Locked-out users and users who must change their password get no tokens.
- DataTransfer needs per-area admin roles; exports exclude credentials by default.
- Inline JavaScript in custom views is blocked by the CSP.
- Logos and backgrounds are served only as PNG, JPEG or WebP.
- `IdentityServer:AddXForwardedProtoMiddleware` is ignored.

### Recommended after the update

- **Renew the signing certificate.** Tokens issued by older versions stay valid until they expire;
  a new certificate invalidates them (all sessions and tokens expire once).
- Make sure `PublicOrigin` is set.
- Run the checks in the upgrade guide (pods ready, issuer unchanged, `https://` endpoints, logins work).

---

## 7.26.5001

- Runs on **.NET 11**.
- Captcha works in chiseled container images (no fontconfig required).
- Dev container image ships with an HTTPS certificate generated at build time.
