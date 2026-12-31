FROM node:26.13.1-trixie-slim@sha256:abe7e5a82b61a8ef67b315b85497c9e65173387ccf2f4a029248184b8e020be5 AS web
WORKDIR /src/client
COPY client/package.json client/package-lock.json ./
COPY client/patches/ patches/
RUN npm ci --no-audit --no-fund
COPY client/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0.101-resolute@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS publish
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY EsWe.Service/EsWe.Service.csproj EsWe.Service/packages.lock.json EsWe.Service/
RUN dotnet restore EsWe.Service/EsWe.Service.csproj --locked-mode
COPY EsWe.Service/ EsWe.Service/
COPY --from=web /src/client/dist/ client/dist/
RUN dotnet publish EsWe.Service/EsWe.Service.csproj -c Release --no-restore -p:UseAppHost=false -o /publish \
    && test -s /publish/wwwroot/index.html

FROM mcr.microsoft.com/dotnet/aspnet:11.0.1-resolute@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8000 \
    ASPNETCORE_ENVIRONMENT=Production \
    HOME=/app/data
COPY --from=publish /publish/ ./
COPY LICENSE THIRD-PARTY-NOTICES ./
RUN mkdir -p /app/data && chown "$APP_UID:$APP_UID" /app/data
USER $APP_UID
VOLUME ["/app/data"]
EXPOSE 8000

# The Ubuntu runtime has Bash but no curl or wget. Probe Kestrel without installing extra packages.
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD bash -ec 'base="${EsWe__BaseUrl:-${BASE_URL:-/}}"; \
        exec 3<>/dev/tcp/127.0.0.1/8000; \
        printf "GET %s/health HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" "${base%/}" >&3; \
        read -r _ status _ <&3; test "$status" = 200'
ENTRYPOINT ["dotnet", "EsWe.Service.dll"]
