# Development image: IdentityServer.NET with HTTPS on port 8443 (self-signed dev certificate).
#
# Built by the NUKE target DockerBuild after the identityserver image of the same version:
#   BASE_IMAGE  = ghcr.io/jugstalt/identityserver-net:<version>
#   CERT_BUILD  = <version>; busts the layer cache, so every release gets a fresh certificate
#                 (dotnet dev-certs creates it valid for one year from the build)

ARG BASE_IMAGE=ghcr.io/jugstalt/identityserver-net:latest

# --- Stage 1: generate a fresh HTTPS dev certificate at build time ---
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS certgen

ARG CERT_BUILD=dev
RUN echo "cert build: $CERT_BUILD" \
    && dotnet dev-certs https -ep /is-net-dev-https.pfx -p is-net-dev

# --- Stage 2: runtime image ---
FROM ${BASE_IMAGE}

WORKDIR /app
COPY override/ .
# --chmod=0644 makes the certificate readable by the non-root app user (the chiseled image runs
# as $APP_UID); without it the file is copied root-owned 0600 and Kestrel fails with
# "Access to the path '/app/is-net-dev-https.pfx' is denied".
COPY --from=certgen --chmod=0644 /is-net-dev-https.pfx ./is-net-dev-https.pfx

ENV ASPNETCORE_ENVIRONMENT=Development
ENV ASPNETCORE_URLS=http://*:8080;https://*:8443
EXPOSE 8080
EXPOSE 8443

ENTRYPOINT ["dotnet", "IdentityServer.dll", "--customAppSettings=dev-https"]
