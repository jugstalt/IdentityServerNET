Installation with Docker Compose
=================================

**Docker Compose** is the quickest way to run *IdentityServerNET* in your own environment.
All settings are managed in a single ``.env`` file and can be copied directly into other
projects.

The required files are located in the repository under
`deploy/docker/ <https://github.com/jugstalt/IdentityServerNET/tree/main/deploy/docker>`_
(``docker-compose.yml`` and the template ``.env.example``).

.. important::

    Updating from version ``7.26.5001`` or older? Read :doc:`upgrade-security-release` first - it works without
    configuration changes; the admin page *Security Check* shows what should be tightened.

Quick start
-----------

.. code:: bash

    git clone https://github.com/jugstalt/IdentityServerNET.git
    cd IdentityServerNET/deploy/docker
    cp .env.example .env
    # set IDENTITYSERVER__SIGNINGCREDENTIAL__CERTPASSWORD in .env (required), e.g. with
    #   openssl rand -base64 32
    docker compose up -d

The application will then be available at http://localhost:8080.

.. warning::

    **Before exposing the server:**

    * The templates run with ``ASPNETCORE_ENVIRONMENT=Production`` and switch seeding on
      explicitly with ``IDENTITYSERVER__MIGRATIONS__ENABLED=true``. **Do not switch to
      ``Development``** on a reachable server: Development mode shows detailed exception
      pages (stack traces), logs personally identifiable information (``ShowPII``) and
      sends no HSTS header. The server logs a warning when it runs in Development with a
      non-local ``PublicOrigin``.
    * Do not keep any placeholder value (``CHANGE-ME``, ``Change-This-Password!``).
      Replace every password and secret with a long, random value.
    * Leave ``IDENTITYSERVER__MIGRATIONS__ADMINPASSWORD`` unset to have a random admin
      password generated and printed once to the log. This one-time password must be
      changed at the first login. ``CHANGE-ME`` is ignored (treated as not set).

On the first start the admin user ``admin@is.net`` is created; its password
is printed once to the container log:

.. code:: bash

    docker compose logs identityserver | grep -A1 "created"

Files
-----

``docker-compose.yml``
~~~~~~~~~~~~~~~~~~~~~~

.. code:: yaml

    services:
      identityserver:
        image: ghcr.io/jugstalt/identityserver-net:${IDENTITYSERVER_TAG:-latest}
        container_name: identityserver-net
        ports:
          - "${IDENTITYSERVER_PORT:-8080}:8080"
        env_file:
          - .env
        environment:
          IDENTITYSERVER__SIGNINGCREDENTIAL__CERTPASSWORD: ${IDENTITYSERVER__SIGNINGCREDENTIAL__CERTPASSWORD:?set IDENTITYSERVER__SIGNINGCREDENTIAL__CERTPASSWORD in .env}
          IDENTITYSERVER__PUBLICORIGIN: ${IDENTITYSERVER__PUBLICORIGIN:-http://localhost:8080}
          ASPNETCORE_ENVIRONMENT: ${ASPNETCORE_ENVIRONMENT:-Production}
          IDENTITYSERVER__MIGRATIONS__ENABLED: ${IDENTITYSERVER__MIGRATIONS__ENABLED:-true}
        volumes:
          - identityserver-data:/home/app
        restart: unless-stopped

    volumes:
      identityserver-data:

The volume is mounted at ``/home/app`` (not ``/home/app/identityserver-net``) so that
Docker correctly inherits the file ownership from the image (``app`` user).

``.env``
~~~~~~~~

All settings live in the ``.env`` file. Variable names use ``__`` as the separator for
hierarchical ASP.NET Core configuration values.

Essential settings
------------------

.. list-table::
   :widths: 45 55
   :header-rows: 1

   * - Variable
     - Description
   * - ``IDENTITYSERVER_PORT``
     - External port on the host (default: ``8080``)
   * - ``IDENTITYSERVER__PUBLICORIGIN``
     - Public URL of the server, e.g. ``https://auth.example.com``.
       Must match the URL clients use to reach the server.
   * - ``IDENTITYSERVER__APPLICATIONTITLE``
     - Title shown in the browser tab and on the login page
   * - ``IDENTITYSERVER__SIGNINGCREDENTIAL__CERTPASSWORD``
     - **Required.** Password for the auto-generated signing certificate; a long random value (``openssl rand -base64 32``). Keep it: changing it later makes the stored certificate unreadable.

Database / Storage
------------------

**LiteDB** is used by default (file-based, no extra service required).
SQL Server, PostgreSQL, SQLite, and MongoDB are also available:

.. list-table::
   :widths: 45 55
   :header-rows: 1

   * - Variable
     - Example value
   * - ``IDENTITYSERVER__CONNECTIONSTRINGS__LITEDB``
     - ``/home/app/identityserver-net/is_identityserver-net.db``
   * - ``IDENTITYSERVER__CONNECTIONSTRINGS__SQLSERVER``
     - ``Server=db;Database=IdentityServerNET;User Id=sa;Password=...``
   * - ``IDENTITYSERVER__CONNECTIONSTRINGS__POSTGRES``
     - ``Host=db;Database=identityservernet;Username=postgres;Password=...``
   * - ``IDENTITYSERVER__CONNECTIONSTRINGS__SQLITE``
     - ``Data Source=/home/app/identityserver-net/is.sqlite``
   * - ``IDENTITYSERVER__CONNECTIONSTRINGS__MONGODB``
     - ``mongodb://mongo:27017``

Only **one** connection string may be set at a time.

Passkey (WebAuthn / FIDO2)
--------------------------

Passkeys enable passwordless authentication using biometrics or hardware security keys.

.. list-table::
   :widths: 55 45
   :header-rows: 1

   * - Variable
     - Description
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__ALLOWPASSWORDLESS``
     - ``true`` – enable passwordless first-factor sign-in via passkey
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__ALLOWSECONDFACTOR``
     - ``true`` – enable passkey as a second factor after username/password
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__SERVERDOMAIN``
     - WebAuthn Relying Party ID, e.g. ``example.com``. Leave empty to inherit from the request host.
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__RELYINGPARTYNAME``
     - Human-readable name shown in the authenticator during registration

Migrations (Seeding)
--------------------

.. note::

    Seeding runs when ``IDENTITYSERVER__MIGRATIONS__ENABLED=true`` is set — in any
    environment, Production included. If the flag is not set, seeding only runs in
    ``Development`` (previous behavior); ``false`` switches it off everywhere.
    Seeding creates missing entries on start and never overwrites existing data.

Migrations are defined as environment variables in the ``.env`` file:

.. code:: bash

    ASPNETCORE_ENVIRONMENT=Production
    IDENTITYSERVER__MIGRATIONS__ENABLED=true
    # optional – if unset, a random password is generated and logged once
    IDENTITYSERVER__MIGRATIONS__ADMINPASSWORD=CHANGE-ME

    # Identity Resources
    IDENTITYSERVER__MIGRATIONS__IDENTITYRESOURCES__0__NAME=openid
    IDENTITYSERVER__MIGRATIONS__IDENTITYRESOURCES__1__NAME=profile
    IDENTITYSERVER__MIGRATIONS__IDENTITYRESOURCES__2__NAME=role

    # API Resource with scopes
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__NAME=my-api
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__APISECRET=CHANGE-ME
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__SCOPES__0__NAME=read
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__SCOPES__1__NAME=write

    # Roles
    IDENTITYSERVER__MIGRATIONS__ROLES__0__NAME=admin
    IDENTITYSERVER__MIGRATIONS__ROLES__1__NAME=user

    # Users
    IDENTITYSERVER__MIGRATIONS__USERS__0__NAME=alice@example.com
    IDENTITYSERVER__MIGRATIONS__USERS__0__PASSWORD=CHANGE-ME
    IDENTITYSERVER__MIGRATIONS__USERS__0__ROLES__0=admin

    # Web Application Client (Authorization Code + PKCE)
    IDENTITYSERVER__MIGRATIONS__CLIENTS__0__CLIENTTYPE=WebApplication
    IDENTITYSERVER__MIGRATIONS__CLIENTS__0__CLIENTID=my-webapp
    IDENTITYSERVER__MIGRATIONS__CLIENTS__0__CLIENTSECRET=CHANGE-ME
    IDENTITYSERVER__MIGRATIONS__CLIENTS__0__CLIENTURL=https://myapp.example.com
    IDENTITYSERVER__MIGRATIONS__CLIENTS__0__SCOPES__0=openid
    IDENTITYSERVER__MIGRATIONS__CLIENTS__0__SCOPES__1=profile
    IDENTITYSERVER__MIGRATIONS__CLIENTS__0__SCOPES__2=role

    # API Client (Client Credentials)
    IDENTITYSERVER__MIGRATIONS__CLIENTS__1__CLIENTTYPE=ApiClient
    IDENTITYSERVER__MIGRATIONS__CLIENTS__1__CLIENTID=my-service
    IDENTITYSERVER__MIGRATIONS__CLIENTS__1__CLIENTSECRET=CHANGE-ME
    IDENTITYSERVER__MIGRATIONS__CLIENTS__1__SCOPES__0=my-api
    IDENTITYSERVER__MIGRATIONS__CLIENTS__1__SCOPES__1=my-api.read

    # JavaScript / SPA Client (no secret)
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__CLIENTTYPE=JavascriptClient
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__CLIENTID=my-spa
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__CLIENTURL=https://spa.example.com
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__SCOPES__0=openid
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__SCOPES__1=profile

Behind a reverse proxy
----------------------

When *IdentityServerNET* runs behind nginx, Traefik, or another TLS-terminating proxy,
set the following variables:

.. code:: bash

    IDENTITYSERVER__PUBLICORIGIN=https://auth.example.com
    IDENTITYSERVER__USEHTTPSREDIRECTION=false
    # Address/network the proxy reaches the container from (Docker networks: 172.16.0.0/12).
    # Forwarded headers (client IP, https, host) are only accepted from these addresses.
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS=172.16.0.0/12

Requests whose host is not the ``PublicOrigin`` host (or ``localhost``) are rejected with ``400``.
If other containers call the server by its service name, add it: ``IDENTITYSERVER__ALLOWEDHOSTS=identityserver``.
See :doc:`configuration` (reverse proxy section) for details.
