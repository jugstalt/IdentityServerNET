Installation mit Docker
=======================

Folgende Images stehen in der *GitHub Container Registry* (``ghcr.io``) bereit.
Tags: ``{version}`` (z. B. ``7.26.5002``), ``{major.minor}`` (z. B. ``7.26``) und ``latest``.

* ``ghcr.io/jugstalt/identityserver-net:{tag}``:

  Der IdentityServer in einer *Default*-Konfiguration. Die Applikation wird im Container 
  auf Port 8080 gestartet. Das Image basiert auf dem *chiseled* ASP.NET Core-Image
  (keine Shell, läuft als Nicht-Root-Benutzer ``app``).

  .. code:: bash

    docker run -d -p 8080:8080 --name is-net ghcr.io/jugstalt/identityserver-net:latest

  Die Anwendung läuft damit unter http://localhost:8080

  Ein vollständiges Setup (Volume, Passwort für das Signatur-Zertifikat, Einstellungen)
  beschreibt :doc:`installation-docker-compose`.

* ``ghcr.io/jugstalt/identityserver-net-dev:{tag}``:

  Ein Image, das als lokaler IdentityServer für die Anwendungsentwicklung genutzt werden kann.
  Da für die Anmeldung von Anwendungen *HTTPS* erforderlich ist, wird der *IdentityServerNET* 
  in diesem Container unter Port 8443 und mit *HTTPS* unter Verwendung eines selbstsignierten 
  Entwicklerzertifikats gestartet. Das Zertifikat wird beim Bauen des Images erzeugt und ist
  ein Jahr gültig; jedes Release bekommt ein neues. Ist es abgelaufen, ein aktuelles Image verwenden.

  .. code:: bash

    docker run -d -p 8443:8443 --name is-net-dev ghcr.io/jugstalt/identityserver-net-dev:latest

  Die Anwendung läuft damit unter https://localhost:8443

Benutzerdefinierte Images erstellen
-----------------------------------

Benutzerdefinierte Images (eigene Konfiguration, Einstellungen oder Plugins) leiten von
``ghcr.io/jugstalt/identityserver-net:{tag}`` ab. Ein Dockerfile könnte wie folgt aussehen:

.. code:: docker

    FROM ghcr.io/jugstalt/identityserver-net:7.26

    WORKDIR /app

    # use an override directory with 
    # custom config, settings and plugin files
    COPY override/ .

Images aus dem Quellcode bauen
------------------------------

Die Images werden mit dem NUKE-Build des Repositorys gebaut (Dockerfiles unter ``deploy/docker``):

.. code:: bash

    ./build.cmd DockerBuild
    # ohne Docker Desktop, z. B. mit wslc oder podman
    ./build.cmd DockerBuild --container-cli wslc
