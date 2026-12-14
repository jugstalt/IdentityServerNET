FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled

# Built by the NUKE target DockerBuild: the context is artifacts/docker/identityserver, where
# app/ is the published app (linux-x64) and override/ holds this folder's override/ files.
# Works with docker, wslc and podman (no SDK, no multi-stage).
#
# Chiseled image: no shell, no package manager, runs as the non-root user 'app' ($APP_UID).
# No extra packages needed for SkiaSharp (captcha rendering): the app uses
# SkiaSharp.NativeAssets.Linux.NoDependencies (no fontconfig) and embedded fonts.

# not 80 => errors with RunAsNonRoot
EXPOSE 8080
ENV ASPNETCORE_URLS=http://*:8080
# readOnlyRootFilesystem = true works with this:
ENV DOTNET_EnableDiagnostics=0

WORKDIR /app
COPY app/ .
# files that override the published app (appsettings.json with the Kestrel endpoint)
COPY override/ .

# data (storage, signing certificates, database files) is written to /home/app/identityserver-net;
# mount a volume at /home/app so it keeps the ownership of the app user
USER $APP_UID

ENTRYPOINT ["dotnet", "IdentityServer.dll"]
