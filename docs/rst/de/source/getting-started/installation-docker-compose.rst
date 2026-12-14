Installation mit Docker Compose
================================

Mit **Docker Compose** lässt sich *IdentityServerNET* am einfachsten in einer eigenen
Umgebung starten. Alle Einstellungen werden in einer zentralen ``.env``-Datei verwaltet
und können von dort direkt in andere Projekte übernommen werden.

Die notwendigen Dateien befinden sich im Repository unter
`deploy/docker/ <https://github.com/jugstalt/IdentityServerNET/tree/main/deploy/docker>`_
(``docker-compose.yml`` und die Vorlage ``.env.example``).

.. important::

    Update von Version ``7.26.5001`` oder älter? Zuerst :doc:`upgrade-security-release` lesen - es funktioniert
    ohne Config-Änderung; die Admin-Seite *Security Check* zeigt, was nachgeschärft werden sollte.

Schnellstart
------------

.. code:: bash

    git clone https://github.com/jugstalt/IdentityServerNET.git
    cd IdentityServerNET/deploy/docker
    cp .env.example .env
    # IDENTITYSERVER__SIGNINGCREDENTIAL__CERTPASSWORD in .env setzen (Pflicht), z. B. mit
    #   openssl rand -base64 32
    docker compose up -d

Die Anwendung ist danach unter http://localhost:8080 erreichbar.

.. warning::

    **Bevor der Server erreichbar gemacht wird:**

    * Die Vorlagen laufen mit ``ASPNETCORE_ENVIRONMENT=Production`` und schalten das
      Seeding explizit mit ``IDENTITYSERVER__MIGRATIONS__ENABLED=true`` ein. **Nicht auf
      ``Development`` umstellen**, wenn der Server erreichbar ist: Im Development-Modus
      zeigt der Server detaillierte Fehlerseiten (Stacktraces), protokolliert
      personenbezogene Daten (``ShowPII``) und sendet keine HSTS-Header. Läuft der Server
      in Development mit einer nicht-lokalen ``PublicOrigin``, schreibt er eine Warnung ins Log.
    * Keine Platzhalter (``CHANGE-ME``, ``Change-This-Password!``) übernehmen. Alle
      Passwörter und Secrets durch lange, zufällige Werte ersetzen.
    * ``IDENTITYSERVER__MIGRATIONS__ADMINPASSWORD`` nicht setzen, dann wird ein zufälliges
      Admin-Passwort erzeugt und einmalig im Log ausgegeben. Dieses Einmalpasswort muss
      beim ersten Login geändert werden. ``CHANGE-ME`` wird ignoriert (gilt als nicht gesetzt).

Beim ersten Start wird der Admin-Benutzer ``admin@is.net`` angelegt; sein
Passwort wird einmalig im Container-Log ausgegeben:

.. code:: bash

    docker compose logs identityserver | grep -A1 "created"

Dateien
-------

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

Das Volume wird bei ``/home/app`` eingehängt (nicht bei ``/home/app/identityserver-net``),
damit Docker die Dateirechte aus dem Image (Benutzer ``app``) korrekt übernimmt.

``.env``
~~~~~~~~

Alle Einstellungen stehen in der ``.env``-Datei. Die Variablennamen verwenden ``__``
als Trennzeichen für hierarchische ASP.NET Core-Konfigurationswerte.

Wichtige Grundeinstellungen
---------------------------

.. list-table::
   :widths: 45 55
   :header-rows: 1

   * - Variable
     - Beschreibung
   * - ``IDENTITYSERVER_PORT``
     - Externer Port auf dem Host (Standard: ``8080``)
   * - ``IDENTITYSERVER__PUBLICORIGIN``
     - Öffentliche URL des Servers, z. B. ``https://auth.example.com``.
       Muss mit der URL übereinstimmen, unter der Clients den Server erreichen.
   * - ``IDENTITYSERVER__APPLICATIONTITLE``
     - Titel in der Titelleiste und auf der Anmeldeseite
   * - ``IDENTITYSERVER__SIGNINGCREDENTIAL__CERTPASSWORD``
     - **Pflicht.** Passwort für das automatisch erzeugte Signatur-Zertifikat; ein langer Zufallswert (``openssl rand -base64 32``). Nicht mehr ändern: sonst ist das gespeicherte Zertifikat nicht mehr lesbar.

Datenbank / Speicher
--------------------

Standardmäßig wird **LiteDB** verwendet (dateibasiert, kein zusätzlicher Dienst nötig).
Alternativ stehen SQL Server, PostgreSQL, SQLite und MongoDB zur Verfügung:

.. list-table::
   :widths: 45 55
   :header-rows: 1

   * - Variable
     - Beispielwert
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

Es darf immer nur **eine** Connection String gesetzt sein.

Passkey (WebAuthn / FIDO2)
--------------------------

Passkeys ermöglichen die passwortlose Anmeldung per Biometrie oder Hardware-Schlüssel.

.. list-table::
   :widths: 55 45
   :header-rows: 1

   * - Variable
     - Beschreibung
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__ALLOWPASSWORDLESS``
     - ``true`` – passwortlose Erstfaktor-Anmeldung aktivieren
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__ALLOWSECONDFACTOR``
     - ``true`` – Passkey als zweiten Faktor nach Benutzername/Passwort aktivieren
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__SERVERDOMAIN``
     - WebAuthn Relying Party ID, z. B. ``example.com``. Leer lassen = vom Request-Host ableiten.
   * - ``IDENTITYSERVER__LOGIN__PASSKEY__RELYINGPARTYNAME``
     - Anzeigename im Authenticator während der Registrierung

Migrationen (Seeding)
---------------------

.. note::

    Das Seeding läuft, wenn ``IDENTITYSERVER__MIGRATIONS__ENABLED=true`` gesetzt ist — in
    jeder Umgebung, auch in Production. Ohne das Flag läuft es nur in ``Development``
    (bisheriges Verhalten); ``false`` schaltet es überall ab. Das Seeding legt fehlende
    Einträge beim Start an und überschreibt niemals vorhandene Daten.

In der ``.env``-Datei können Migrationen über Umgebungsvariablen definiert werden:

.. code:: bash

    ASPNETCORE_ENVIRONMENT=Production
    IDENTITYSERVER__MIGRATIONS__ENABLED=true
    # optional – ohne Wert wird ein Zufallspasswort erzeugt und einmalig geloggt
    IDENTITYSERVER__MIGRATIONS__ADMINPASSWORD=CHANGE-ME

    # Identity Resources
    IDENTITYSERVER__MIGRATIONS__IDENTITYRESOURCES__0__NAME=openid
    IDENTITYSERVER__MIGRATIONS__IDENTITYRESOURCES__1__NAME=profile
    IDENTITYSERVER__MIGRATIONS__IDENTITYRESOURCES__2__NAME=role

    # API Resource mit Scopes
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__NAME=my-api
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__APISECRET=CHANGE-ME
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__SCOPES__0__NAME=read
    IDENTITYSERVER__MIGRATIONS__APIRESOURCES__0__SCOPES__1__NAME=write

    # Rollen
    IDENTITYSERVER__MIGRATIONS__ROLES__0__NAME=admin
    IDENTITYSERVER__MIGRATIONS__ROLES__1__NAME=user

    # Benutzer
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

    # JavaScript / SPA Client (kein Secret)
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__CLIENTTYPE=JavascriptClient
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__CLIENTID=my-spa
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__CLIENTURL=https://spa.example.com
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__SCOPES__0=openid
    IDENTITYSERVER__MIGRATIONS__CLIENTS__2__SCOPES__1=profile

Hinter einem Reverse Proxy
--------------------------

Wenn *IdentityServerNET* hinter nginx, Traefik oder einem anderen TLS-Terminator läuft,
müssen folgende Einstellungen gesetzt werden:

.. code:: bash

    IDENTITYSERVER__PUBLICORIGIN=https://auth.example.com
    IDENTITYSERVER__USEHTTPSREDIRECTION=false
    # Adresse/Netz, aus dem der Proxy den Container erreicht (Docker-Netzwerke: 172.16.0.0/12).
    # Forwarded-Header (Client-IP, https, Host) werden nur von diesen Adressen übernommen.
    IDENTITYSERVER__FORWARDEDHEADERS__KNOWNNETWORKS=172.16.0.0/12

Anfragen, deren Host nicht der Host von ``PublicOrigin`` (oder ``localhost``) ist, werden mit ``400`` abgelehnt.
Rufen andere Container den Server über seinen Service-Namen auf, diesen ergänzen: ``IDENTITYSERVER__ALLOWEDHOSTS=identityserver``.
Details: :doc:`configuration` (Abschnitt Reverse Proxy).
