# Multi-stage Linux image for CuttingOptimizer.Web (single-replica web + durable worker).
# Carbon Design System assets are committed under src/CuttingOptimizer.Ui/wwwroot and
# IBM Plex fonts are embedded in CuttingOptimizer.Infrastructure, so no Node/npm stage
# or host font installation is required.

FROM mcr.microsoft.com/dotnet/sdk:10.0.403 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props CuttingOptimizer.sln ./
COPY src/CuttingOptimizer.Domain/ src/CuttingOptimizer.Domain/
COPY src/CuttingOptimizer.Application/ src/CuttingOptimizer.Application/
COPY src/CuttingOptimizer.Persistence/ src/CuttingOptimizer.Persistence/
COPY src/CuttingOptimizer.Infrastructure/ src/CuttingOptimizer.Infrastructure/
COPY src/CuttingOptimizer.Shared/ src/CuttingOptimizer.Shared/
COPY src/CuttingOptimizer.Ui/ src/CuttingOptimizer.Ui/
COPY src/CuttingOptimizer.Web/ src/CuttingOptimizer.Web/

# Copy sources before restore so the Web SDK sees wwwroot/ static web assets and
# includes Microsoft.AspNetCore.App.Internal.Assets identically to packages.lock.json.
RUN dotnet restore src/CuttingOptimizer.Web/CuttingOptimizer.Web.csproj --locked-mode

RUN dotnet publish src/CuttingOptimizer.Web/CuttingOptimizer.Web.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Pre-create the Data Protection key ring directory owned by the non-root 'app' user (UID/GID 1654)
# so freshly initialized named volumes remain writable without root privileges.
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys \
    && chown -R app:app /home/app/.aspnet

COPY --from=build --chown=app:app /app/publish ./

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

USER app

ENTRYPOINT ["dotnet", "CuttingOptimizer.Web.dll"]
