Installation with Docker
========================

The following images are available on the *GitHub Container Registry* (``ghcr.io``).
Tags: ``{version}`` (e.g. ``7.26.5002``), ``{major.minor}`` (e.g. ``7.26``) and ``latest``.

* ``ghcr.io/jugstalt/identityserver-net:{tag}``:

  IdentityServer in a *default* configuration. The application is started 
  on port 8080 within the container. The image is based on the *chiseled* ASP.NET Core
  image (no shell, runs as non-root user ``app``).

  .. code:: bash

    docker run -d -p 8080:8080 --name is-net ghcr.io/jugstalt/identityserver-net:latest

  The application will be accessible at http://localhost:8080

  For a complete setup (volume, signing certificate password, settings) see
  :doc:`installation-docker-compose`.

* ``ghcr.io/jugstalt/identityserver-net-dev:{tag}``:

  An image designed as a local IdentityServer for application development.
  Since HTTPS is required for application login, *IdentityServerNET* is started 
  in this container on port 8443 with *HTTPS* using a self-signed developer 
  certificate. The certificate is created when the image is built and is valid for one
  year; every release gets a new one, so use a current image when it has expired.

  .. code:: bash

    docker run -d -p 8443:8443 --name is-net-dev ghcr.io/jugstalt/identityserver-net-dev:latest

  The application will be accessible at https://localhost:8443

Building Custom Images
----------------------

Custom images (own configuration, settings or plugins) derive from
``ghcr.io/jugstalt/identityserver-net:{tag}``. A Dockerfile might look like this:

.. code:: docker

    FROM ghcr.io/jugstalt/identityserver-net:7.26

    WORKDIR /app

    # use an override directory with 
    # custom config, settings and plugin files
    COPY override/ .

Building the Images from Source
-------------------------------

The images are built with the NUKE build of the repository (Dockerfiles in ``deploy/docker``):

.. code:: bash

    ./build.cmd DockerBuild
    # without Docker Desktop, e.g. with wslc or podman
    ./build.cmd DockerBuild --container-cli wslc
