Upgrading to the v7 security release
====================================

This release fixes several security vulnerabilities; all installations should update. It explains what
changes for an existing installation (versions up to and including ``7.26.5001``) and how to tighten
the configuration afterwards.

.. note::

    **The update works without configuration changes.** As long as ``IdentityServer:Security:Mode`` is
    not set, the server runs in the ``Compatible`` mode: settings that are missing fall back to values
    that keep existing installations working - also behind a reverse proxy or ingress controller.
    The admin page **Security Check** then shows which settings should be tightened.

Security mode
-------------

.. code:: javascript

    "IdentityServer": {
        "Security": {
            "Mode": "Strict"   // Compatible (default) | Strict
        }
    }

The mode only decides what happens when a setting is **missing**. Settings you configure explicitly
always apply, in both modes.

.. list-table::
   :header-rows: 1
   :widths: 28 36 36

   * - Missing setting
     - ``Compatible`` (default)
     - ``Strict``
   * - ``ForwardedHeaders:KnownProxies`` / ``KnownNetworks``
     - Forwarded headers are accepted from loopback **and all private networks** (``10.0.0.0/8``,
       ``172.16.0.0/12``, ``192.168.0.0/16``, ``fc00::/7``)
     - Forwarded headers are accepted from loopback only
   * - ``AllowedHosts``
     - Requests for other host names than the ``PublicOrigin`` host are **reported, not rejected**
     - Requests for unknown host names get ``400 Bad Request``
   * - ``IssuerUri``
     - The issuer is derived from the request, as in earlier versions
     - The issuer is ``PublicOrigin``
   * - ``PublicOrigin``
     - Links in e-mails are built from the request
     - The server does not start

Independent of the mode, some changes affect clients, admins and custom views - see
:ref:`upgrade-behaviour`.

Recommended steps after the update
----------------------------------

1. Log in as system administrator and open **Admin → Security Check**. The start page of the admin
   area shows a summary as long as there are open points. The same findings are written to the log at
   startup.
2. Work through the points below. Points marked as *observed* are based on real requests: let the
   server run for a while (with typical traffic, health probes and internal callers) before relying on
   them. With several instances or pods, each one shows its own observations.
3. When all points are resolved, set ``IdentityServer:Security:Mode`` to ``Strict``.

.. _upgrade-hardening:

Trusted proxies (``ForwardedHeaders``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Headers such as ``X-Forwarded-For`` decide which client IP address the server sees (rate limiting, bot
detection) and which scheme and host it uses. They must only be accepted from your own proxies. In the
``Compatible`` mode every host in a private network is trusted - configure the network or addresses of
your proxy as narrowly as possible:

.. code:: yaml

    # Kubernetes: configmap.yaml - pod network of the ingress controller
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS: "10.244.0.0/16"

.. code:: bash

    # Docker Compose: .env - network of the proxy container
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS=172.18.0.0/16

Single proxy addresses go into ``IDENTITYSERVER__FORWARDEDHEADERS__KNOWNPROXIES``. The IP addresses of
the ingress pods can be found with ``kubectl get pods -n <ingress-namespace> -o wide``, the Docker
network with ``docker network inspect <network>``.

The Security Check reports requests with forwarded headers from addresses that are **not** trusted
(the headers are ignored for them) - if that is your proxy, add its address. Without trusted proxy,
all clients share the proxy's IP address (one rate limit for everybody) and the server sees ``http``
instead of ``https``.

All options are described in :doc:`configuration` (section *Reverse proxy, forwarded headers and host
filtering*).

Host filtering (``AllowedHosts``)
~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~

Links in e-mails, the issuer and the addresses in the discovery document must always point to your
public address. Host filtering rejects requests for unknown host names. In the ``Compatible`` mode it
only reports them: the Security Check lists the host names it has seen. Add the legitimate ones -
typically internal service names other containers use:

.. code:: yaml

    IDENTITYSERVER__ALLOWEDHOSTS: "identityserver,identityserver.<namespace>.svc.cluster.local"

As soon as ``AllowedHosts`` is set (or the mode is ``Strict``), requests for other hosts get
``400 Bad Request``. ``PublicOrigin`` and ``localhost`` are always allowed.

Health probes and monitoring that call the server by IP address must then send a known host:

.. code:: yaml

    livenessProbe:
      httpGet:
        path: /.well-known/openid-configuration
        port: 8080
        httpHeaders:
          - name: Host
            value: localhost

Issuer (``IssuerUri``)
~~~~~~~~~~~~~~~~~~~~~~

Clients check that the ``iss`` of every token matches the issuer they expect. In the ``Compatible``
mode the issuer is still derived from the request host, which a caller can influence. The Security
Check shows the issuer derived from real requests and warns when it differs from the value
``Strict`` would use (``PublicOrigin`` without trailing slash). Pin the value your clients expect:

.. code:: yaml

    IDENTITYSERVER__ISSUERURI: "https://auth.example.com"

``PublicOrigin``
~~~~~~~~~~~~~~~~

``IDENTITYSERVER__PUBLICORIGIN`` is the basis for links in e-mails, host filtering and the issuer. It
must contain exactly the URL your users and clients use (with path, if the server runs under a path).

Production mode and seeding
~~~~~~~~~~~~~~~~~~~~~~~~~~~

Older templates set ``ASPNETCORE_ENVIRONMENT=Development``. ``Development`` is meant for local
development only (detailed error pages, logging of personal data, no HSTS). Switch to ``Production``.
Seeding has its own switch - an existing installation usually does not need it:

.. code:: yaml

    ASPNETCORE_ENVIRONMENT: "Production"
    # only if seeding should still run:
    IDENTITYSERVER__MIGRATIONS__ENABLED: "true"

See :doc:`configuration` (section *Migrations*).

Obsolete settings
~~~~~~~~~~~~~~~~~

These keys from older templates have no effect and can be removed:

.. code:: yaml

    IDENTITYSERVER__CONFIGURE__USEHTTPSREDIRECTION: "false"         # correct: IDENTITYSERVER__USEHTTPSREDIRECTION
    IDENTITYSERVER__CONFIGURE__ADDXFORWARDEDPROTOMIDDLEWARE: "true" # obsolete, use KNOWNNETWORKS
    IDENTITYSERVER__ADDXFORWARDEDPROTOMIDDLEWARE: "true"            # obsolete, logs a warning

Signing certificate
~~~~~~~~~~~~~~~~~~~

**Renew the signing certificate** after the update. Tokens issued by older versions stay valid until
they expire; a new certificate invalidates them. Side effect: all existing sessions and tokens expire
once. The Security Check points this out while the certificate is older than the security release.

.. _upgrade-behaviour:

Behaviour changes in every mode
-------------------------------

**Clients and APIs**

* **Signing API** (``/api/signing``): clients need the scope ``signing-api``. Claims such as ``sub``,
  ``aud``, ``scope`` or ``role`` are rejected, the lifetime is limited to 24 h
  (``IdentityServer:Signing:MaxLifetimeSeconds``), and signed payload tokens have the JWT type
  ``custom+jwt`` instead of ``at+jwt``. Interactive calls require the role
  ``identityserver-signing-administrator``. See :doc:`../accessories/signing`.
* **Secrets Vault API** and **Signing API** only accept genuine access tokens (``typ=at+jwt`` with a
  ``client_id`` claim).
* **Locked users** and users who must change their password get no more tokens.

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
* SVG logos and backgrounds are delivered with a Content Security Policy that blocks scripts.

**Custom views and extensions**

* Inline JavaScript (``<script>`` blocks, ``onclick="..."``) is blocked by the browser. If custom views
  cannot be changed right away, ``IdentityServer:Security:AllowInlineScripts: true`` allows it again
  (reported by the Security Check). See :doc:`../internals/security-headers`.

Troubleshooting
---------------

Most of these symptoms only occur in the ``Strict`` mode or after setting ``KnownNetworks`` /
``AllowedHosts``. To get a broken installation running again quickly, set
``IdentityServer:Security:Mode`` to ``Compatible`` and check the Security Check page.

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
     - Host filtering: the request host is neither ``PublicOrigin`` nor in ``ALLOWEDHOSTS``. Add the host
       or send a matching ``Host`` header (probes).
   * - Pods restart continuously
     - Health probes without ``Host`` header (see *Host filtering*).
   * - Clients report *invalid issuer*
     - Issuer differs from before. Set ``ISSUERURI`` to the previous value.
   * - Server does not start: *Strict requires IdentityServer:PublicOrigin*
     - Set ``PUBLICORIGIN`` or use the ``Compatible`` mode.
   * - Signing API returns ``403``
     - Client lacks the scope ``signing-api``.
   * - Buttons or scripts in custom views do nothing, CSP errors in the browser console
     - Inline JavaScript is blocked. Move it into ``.js`` files or set ``ALLOWINLINESCRIPTS`` temporarily.
