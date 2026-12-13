Upgrading to the v7 security release
====================================

This release fixes several security vulnerabilities; all installations should update. Some of the fixes deliberately change
behaviour. This chapter explains what you have to check **before** and **after** updating an existing
installation (versions up to and including ``7.26.5001``).

.. warning::

    If your server runs behind a reverse proxy, ingress controller or load balancer (Kubernetes,
    Docker Compose with nginx/Traefik, ...), **you must adjust the configuration** - otherwise rate
    limiting affects all users together and the discovery document contains ``http://`` addresses.
    See :ref:`upgrade-required`.

Who has to change what?
-----------------------

.. list-table::
   :header-rows: 1
   :widths: 30 70

   * - Deployment
     - Required changes
   * - Kubernetes with ingress
     - ``KNOWNNETWORKS``, ``Host`` header for health probes, check ``ALLOWEDHOSTS`` and issuer
   * - Docker / Docker Compose behind a proxy
     - ``KNOWNNETWORKS`` (Docker network), check ``ALLOWEDHOSTS`` and issuer
   * - Windows (IIS) / Linux with a proxy **on the same host**
     - Usually nothing - loopback is trusted by default. Check ``PublicOrigin`` and issuer.
   * - Directly reachable without a proxy
     - Check ``PublicOrigin`` and issuer.

Independent of the deployment, some changes affect clients, admins and custom views - see
:ref:`upgrade-behaviour`.

Why the new configuration matters
---------------------------------

The new settings are part of the security fixes. They make sure that values which an outside caller
can influence no longer affect security-relevant decisions.

Forwarded headers only from trusted proxies (``KnownProxies`` / ``KnownNetworks``)
    Headers such as ``X-Forwarded-For`` decide which client IP address the server sees (rate limiting,
    bot detection) and which scheme and host it uses. Such headers must only be accepted from your own
    proxies. The server can only do that if it knows their addresses - without this setting it ignores
    your proxy as well, and then sees only one client IP (the proxy's) and ``http`` instead of ``https``.

Host filter and ``PublicOrigin``
    Links in e-mails, the issuer and the addresses in the discovery document must always point to your
    real public address. ``PublicOrigin`` is now the only source for them, and the host filter rejects
    requests for unknown host names. That is why health probes and internal callers have to send a
    known host (``localhost`` or an entry in ``AllowedHosts``).

Fixed issuer (``IssuerUri``)
    Clients check that the ``iss`` of every token matches the issuer they expect. The issuer is now a
    fixed configuration value; it only has to match the previous value exactly, or clients reject the
    tokens after the update.

Production mode and an explicit seeding flag (``Migrations:Enabled``)
    ``Development`` mode is meant for local development only: it shows detailed error pages, logs more
    data and sends no HSTS header. Seeding now has its own switch, so reachable servers can always run
    in ``Production``. Without an explicit password a random one-time admin password is generated.

Limits for the signing API (``Signing:MaxLifetimeSeconds``)
    Tokens created with the payload signing API are meant for signed data, not for authentication.
    Their content and lifetime are now restricted accordingly (default 24 h).

Rate limit for account e-mails (``RateLimiting:AccountMail``)
    Every registration or *forgot password* submission sends an e-mail. The limit prevents the server
    from being misused to send large numbers of e-mails.

Before the update
-----------------

Write down the current issuer. It must stay exactly the same after the update:

.. code:: bash

    curl -s https://<your-host>/.well-known/openid-configuration | jq -r .issuer

.. code:: powershell

    (Invoke-RestMethod https://<your-host>/.well-known/openid-configuration).issuer

.. _upgrade-required:

Required configuration changes
------------------------------

1. Trust the reverse proxy (``ForwardedHeaders``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Until now the headers ``X-Forwarded-For``, ``X-Forwarded-Proto`` and ``X-Forwarded-Host`` were accepted
**from every client**. Now these headers are only accepted from trusted proxies -
by default only from loopback (``127.0.0.1``, ``::1``).

If your proxy reaches the server from a different address, the server now ignores the headers after the
update:

* every request appears to come from the proxy's IP address, so **all clients share one rate limit**
  (30 requests per minute on ``/connect/token``, 10 per 10 minutes for registration and
  *forgot password*),
* the server sees ``http`` instead of ``https``, so the endpoint addresses in the discovery document
  start with ``http://`` and clients that require HTTPS metadata fail.

Add the proxy's network (or address) - as narrow as possible, because every host in it can fake
client IP addresses:

.. code:: yaml

    # Kubernetes: configmap.yaml - pod network of the ingress controller
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS: "10.244.0.0/16"

.. code:: bash

    # Docker Compose: .env - Docker networks are usually within 172.16.0.0/12
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS=172.18.0.0/16

Single proxy addresses go into ``IDENTITYSERVER__FORWARDEDHEADERS__KNOWNPROXIES``. The IP addresses of
the ingress pods can be found with ``kubectl get pods -n <ingress-namespace> -o wide``, the Docker
network with ``docker network inspect <network>``.

All options are described in :doc:`configuration` (section *Reverse proxy, forwarded headers and host
filtering*).

2. Health probes need a ``Host`` header (Kubernetes)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

New: when ``PublicOrigin`` is set, the server only accepts requests for the host of ``PublicOrigin``,
``localhost`` and the hosts listed in ``AllowedHosts``; all others get ``400 Bad Request``. The kubelet
sends the pod IP as host, so the probes fail and Kubernetes keeps restarting the pod. Add the header to
**both** probes in ``deployment.yaml``:

.. code:: yaml

    livenessProbe:
      httpGet:
        path: /.well-known/openid-configuration
        port: 8080
        httpHeaders:
          - name: Host
            value: localhost

The same applies to external monitoring that calls the server by IP address.

3. ``PublicOrigin`` must be set
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

``IDENTITYSERVER__PUBLICORIGIN`` is now the basis for the issuer, the host filter and all links in
e-mails. It must contain exactly the URL your users and clients use (with path, if the server runs under
a path). Without ``PublicOrigin`` the host filter is off and links are built from the request.

Check these settings
--------------------

4. Internal calls via service name (``AllowedHosts``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

If other pods or containers call the server directly - e.g. an API with
``Authority=http://identityserver:8080`` - they now get ``400 Bad Request``. Allow the internal names:

.. code:: yaml

    IDENTITYSERVER__ALLOWEDHOSTS: "identityserver,identityserver.<namespace>.svc.cluster.local"

Requests through the ingress are not affected as long as the ingress forwards the original host
(default for nginx-ingress).

5. Issuer unchanged?
~~~~~~~~~~~~~~~~~~~~

The issuer (``iss``) is now always ``PublicOrigin`` (without trailing slash) and no longer derived from
the request. If the value noted before the update differs (trailing slash, upper/lower case, path),
clients reject the tokens. In that case set the old value explicitly:

.. code:: yaml

    IDENTITYSERVER__ISSUERURI: "<previous issuer>"

6. Remove obsolete keys
~~~~~~~~~~~~~~~~~~~~~~~

These keys from older templates never had an effect (wrong name) or are ignored now:

.. code:: yaml

    IDENTITYSERVER__CONFIGURE__USEHTTPSREDIRECTION: "false"         # correct: IDENTITYSERVER__USEHTTPSREDIRECTION
    IDENTITYSERVER__CONFIGURE__ADDXFORWARDEDPROTOMIDDLEWARE: "true" # obsolete, use KNOWNNETWORKS
    IDENTITYSERVER__ADDXFORWARDEDPROTOMIDDLEWARE: "true"            # obsolete, logs a warning

If TLS ends at the proxy, set ``IDENTITYSERVER__USEHTTPSREDIRECTION`` to ``"false"``.

7. Production mode and seeding
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Older templates set ``ASPNETCORE_ENVIRONMENT=Development``. Never run a reachable server in this mode
(stack traces, logging of personal data, no HSTS). Switch to ``Production``. Seeding is controlled by
its own flag now - an existing installation usually does not need it:

.. code:: yaml

    ASPNETCORE_ENVIRONMENT: "Production"
    # only if seeding should still run:
    IDENTITYSERVER__MIGRATIONS__ENABLED: "true"

See :doc:`configuration` (section *Migrations*).

.. _upgrade-behaviour:

Behaviour changes without configuration
---------------------------------------

**Clients and APIs**

* **Signing API** (``/api/signing``): clients need the scope ``signing-api``. Claims such as ``sub``,
  ``aud``, ``scope`` or ``role`` are rejected, the lifetime is limited to 24 h
  (``IdentityServer:Signing:MaxLifetimeSeconds``), and signed payload tokens have the JWT type
  ``custom+jwt`` instead of ``at+jwt``. Interactive calls require the role
  ``identityserver-signing-administrator``. See :doc:`../accessories/signing`.
* **Secrets Vault API** and **Signing API** only accept genuine access tokens (``typ=at+jwt`` with a
  ``client_id`` claim).
* **Locked users** and users who must change their password get no more tokens - also not via refresh
  token or the password grant.

**Users**

* **Registration** no longer reveals whether an address already exists. Instead of an error message,
  the owner of the address receives an e-mail (new template ``account-exists.html``). Users of an
  external login now always receive the confirmation e-mail.
* Registration, external-login confirmation and *forgot password* are limited to 10 submissions per IP
  address in 10 minutes (``IdentityServer:RateLimiting:AccountMail``).

**Admins**

* **Data transfer:** each area (users, roles, clients, resources) requires the corresponding admin role.
  Exports contain no credentials (password hashes, 2FA data) unless the system admin explicitly
  includes them.
* **Logos and backgrounds** are only delivered as PNG, JPEG or WebP; old SVG logos are no longer shown.

**Custom views and extensions**

* Inline JavaScript (``<script>`` blocks, ``onclick="..."``) is blocked by the browser. See
  :doc:`../internals/security-headers`.

**Recommendation:** **renew the signing certificate** after the update. Tokens issued by older
versions stay valid until they expire; a new certificate invalidates them. Side effect: all existing sessions and tokens expire once.

After the update
----------------

1. All pods/containers become *ready* (health probes succeed).
2. ``issuer`` in the discovery document is unchanged and all endpoint addresses start with ``https://``.
3. The log contains no warnings about ``TrustAllProxies`` or ``AddXForwardedProtoMiddleware``.
4. A login via a client works, and so do internal API calls.

Troubleshooting
---------------

.. list-table::
   :header-rows: 1
   :widths: 35 65

   * - Symptom
     - Cause and fix
   * - ``429 Too Many Requests`` for many users at once
     - The proxy is not trusted, all requests share its IP address. Set ``KNOWNNETWORKS``/``KNOWNPROXIES``.
   * - Discovery document contains ``http://`` addresses
     - Same cause: ``X-Forwarded-Proto`` of the proxy is ignored. Set ``KNOWNNETWORKS``.
   * - ``400 Bad Request`` (empty page)
     - Host filter: the request host is neither ``PublicOrigin`` nor in ``ALLOWEDHOSTS``. Add the host
       or send a matching ``Host`` header (probes).
   * - Pods restart continuously
     - Health probes without ``Host`` header (see step 2).
   * - Clients report *invalid issuer*
     - Issuer differs from before. Set ``ISSUERURI`` to the previous value.
   * - Signing API returns ``403``
     - Client lacks the scope ``signing-api``.
   * - Buttons or scripts in custom views do nothing, CSP errors in the browser console
     - Inline JavaScript is blocked. Move it into ``.js`` files.
