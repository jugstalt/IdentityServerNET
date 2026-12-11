# FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
FROM mcr.microsoft.com/dotnet/aspnet:11.0

# SkiaSharp (captcha rendering) needs libfontconfig.so.1 to load libSkiaSharp.so,
# plus at least one installed font, otherwise the captcha characters are not drawn.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libfontconfig1 fonts-dejavu-core \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY /artifacts .

# readOnlyRootFilesystem = true works with this:
ENV COMPlus_EnableDiagnostics=0

# ENV ASPNETCORE_URLS=http://*:8080,https://*.8443
# EXPOSE 8080
# EXPOSE 8443

#ENTRYPOINT ["dotnet", "IdentityServer.dll", "--customAppSettings=dev-https"]