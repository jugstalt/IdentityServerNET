# FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled

# No extra packages needed for SkiaSharp (captcha rendering): the app uses
# SkiaSharp.NativeAssets.Linux.NoDependencies (no fontconfig) and embedded fonts.

WORKDIR /app
COPY /artifacts .

# readOnlyRootFilesystem = true works with this:
ENV COMPlus_EnableDiagnostics=0

# ENV ASPNETCORE_URLS=http://*:8080,https://*.8443
# EXPOSE 8080
# EXPOSE 8443

#ENTRYPOINT ["dotnet", "IdentityServer.dll", "--customAppSettings=dev-https"]