# syntax=docker/dockerfile:1
# SQL Data API server. Build from the repository root:
#   docker build -f docker/Dockerfile -t sql-data-api .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-local
WORKDIR /source

COPY global.json Directory.Build.props ./
COPY src/ src/
RUN dotnet publish src/server/FalconSoft.SqlDataApi.Server \
        -c Release -o /app -p:Version=${VERSION} -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# /data is where a connections file lives when SqlDataApi__ConnectionsFile points there; mount a volume on it.
RUN mkdir /data && chown $APP_UID /data
VOLUME /data

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0
EXPOSE 8080

# The image runs as a non-root user and holds no configuration: connections and API keys come from
# environment variables (SqlDataApi__...) or a mounted appsettings file. See docs/docker.md.
USER $APP_UID

HEALTHCHECK --interval=30s --timeout=6s --start-period=15s --retries=3 \
    CMD ["dotnet", "sql-data-api.dll", "healthcheck"]

ENTRYPOINT ["dotnet", "sql-data-api.dll"]
