#nullable enable

using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace IdentityServerNET.Services.Security;

/// <summary>
/// Runtime observations for the admin "Security check" page: things that only show up in real
/// traffic (forwarded headers from untrusted addresses, requests for unknown host names, the issuer
/// the server derives from requests). Kept in memory since the start of this instance - with several
/// instances/pods each one shows its own observations. Each kind of observation is logged once.
/// </summary>
public class SecurityObservations
{
    // Bound the memory an attacker can make us use with random hosts/addresses.
    private const int MaxEntries = 50;

    private readonly ILogger<SecurityObservations> _logger;
    private readonly ConcurrentDictionary<string, Observation> _untrustedForwarders = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Observation> _foreignHosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Observation> _requestIssuers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _logged = new();

    public SecurityObservations(ILogger<SecurityObservations> logger)
    {
        _logger = logger;
    }

    public DateTimeOffset Since { get; } = DateTimeOffset.UtcNow;

    /// <summary>Remote addresses that sent X-Forwarded-* headers but are not trusted proxies.</summary>
    public IReadOnlyList<Observation> UntrustedForwarders => Snapshot(_untrustedForwarders);

    /// <summary>Host names of requests that are not allowed by the host filter.</summary>
    public IReadOnlyList<Observation> ForeignHosts => Snapshot(_foreignHosts);

    /// <summary>Issuers derived from requests while no fixed issuer is configured.</summary>
    public IReadOnlyList<Observation> RequestIssuers => Snapshot(_requestIssuers);

    public void ForwardedHeadersFromUntrustedAddress(string remoteAddress)
    {
        if (Record(_untrustedForwarders, remoteAddress))
        {
            LogOnce("forwarders",
                "SECURITY: X-Forwarded-* headers from {RemoteAddress} were ignored because the address is not a trusted proxy. " +
                "If this is your reverse proxy, add it to IdentityServer:ForwardedHeaders:KnownProxies or KnownNetworks.",
                remoteAddress);
        }
    }

    public void ForeignHost(string host, bool blocked)
    {
        if (Record(_foreignHosts, host))
        {
            LogOnce("hosts",
                blocked
                    ? "SECURITY: Request for host '{Host}' rejected by host filtering. Add it to IdentityServer:AllowedHosts if it is legitimate."
                    : "SECURITY: Request for host '{Host}', which is not the PublicOrigin host. Host filtering only reports in Compatible mode; " +
                      "add legitimate hosts to IdentityServer:AllowedHosts before switching to IdentityServer:Security:Mode=Strict.",
                host);
        }
    }

    public void RequestIssuer(string issuer, string? configuredIssuer)
    {
        if (Record(_requestIssuers, issuer))
        {
            LogOnce("issuer",
                "SECURITY: No fixed issuer is configured; the issuer '{Issuer}' is derived from the request. " +
                "Set IdentityServer:IssuerUri to this value (expected from PublicOrigin: '{ConfiguredIssuer}').",
                issuer, configuredIssuer ?? "-");
        }
    }

    private static bool Record(ConcurrentDictionary<string, Observation> store, string key)
    {
        if (String.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        if (store.TryGetValue(key, out var existing))
        {
            existing.Hit();
            return false;
        }

        if (store.Count >= MaxEntries)
        {
            return false;
        }

        return store.TryAdd(key, new Observation(key));
    }

    private void LogOnce(string kind, string message, params object[] args)
    {
        if (_logged.TryAdd(kind, true))
        {
            _logger.LogWarning(message, args);
        }
    }

    private static IReadOnlyList<Observation> Snapshot(ConcurrentDictionary<string, Observation> store)
        => store.Values.OrderByDescending(o => o.LastSeen).ToList();

    public class Observation
    {
        private long _count = 1;
        private long _lastSeenTicks = DateTimeOffset.UtcNow.UtcTicks;

        public Observation(string value)
        {
            Value = value;
            FirstSeen = DateTimeOffset.UtcNow;
        }

        public string Value { get; }
        public DateTimeOffset FirstSeen { get; }
        public DateTimeOffset LastSeen => new DateTimeOffset(System.Threading.Interlocked.Read(ref _lastSeenTicks), TimeSpan.Zero);
        public long Count => System.Threading.Interlocked.Read(ref _count);

        internal void Hit()
        {
            System.Threading.Interlocked.Increment(ref _count);
            System.Threading.Interlocked.Exchange(ref _lastSeenTicks, DateTimeOffset.UtcNow.UtcTicks);
        }
    }
}
