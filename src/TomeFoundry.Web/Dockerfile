# Tome Foundry Docker edition (linux/amd64).
# Build from the repository root:  docker build -f src/TomeFoundry.Web/Dockerfile -t tomefoundry:dev .
# The product name is fixed at build time:  --build-arg APP_DISPLAY_NAME="My Writing App"

ARG APP_DISPLAY_NAME="Tome Foundry"

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG APP_DISPLAY_NAME
WORKDIR /src

# Restore first so the package layer is cached between source changes.
COPY Directory.Build.props ./
COPY src/TomeFoundry.Domain/TomeFoundry.Domain.csproj src/TomeFoundry.Domain/
COPY src/TomeFoundry.Application/TomeFoundry.Application.csproj src/TomeFoundry.Application/
COPY src/TomeFoundry.Infrastructure/TomeFoundry.Infrastructure.csproj src/TomeFoundry.Infrastructure/
COPY src/TomeFoundry.UI/TomeFoundry.UI.csproj src/TomeFoundry.UI/
COPY src/TomeFoundry.Web/TomeFoundry.Web.csproj src/TomeFoundry.Web/
RUN dotnet restore src/TomeFoundry.Web/TomeFoundry.Web.csproj

COPY src/TomeFoundry.Domain/ src/TomeFoundry.Domain/
COPY src/TomeFoundry.Application/ src/TomeFoundry.Application/
COPY src/TomeFoundry.Infrastructure/ src/TomeFoundry.Infrastructure/
COPY src/TomeFoundry.UI/ src/TomeFoundry.UI/
COPY src/TomeFoundry.Web/ src/TomeFoundry.Web/
RUN dotnet publish src/TomeFoundry.Web/TomeFoundry.Web.csproj -c Release -o /app --no-restore \
    /p:UseAppHost=false "/p:AppDisplayName=${APP_DISPLAY_NAME}"

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
ARG APP_DISPLAY_NAME
LABEL org.opencontainers.image.title="${APP_DISPLAY_NAME}" \
      org.opencontainers.image.description="${APP_DISPLAY_NAME} writing application, Docker edition"

ENV ASPNETCORE_HTTP_PORTS=8080 \
    Hosting__Mode=Cloud \
    Storage__MediaRoot=/data/media \
    Storage__IndexRoot=/data/index \
    DataProtection__KeysRoot=/data/keys

# The app runs as the image's non-root user ($APP_UID = 1654); host folders mounted here must be owned by that UID.
RUN mkdir -p /data/media /data/index /data/keys /data/backups && chown -R "$APP_UID" /data

WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080

# The aspnet image has no curl or wget, so the app checks its own /healthz endpoint.
HEALTHCHECK --interval=30s --timeout=10s --start-period=90s --retries=3 \
    CMD ["dotnet", "TomeFoundry.Web.dll", "--health-check"]

ENTRYPOINT ["dotnet", "TomeFoundry.Web.dll"]
