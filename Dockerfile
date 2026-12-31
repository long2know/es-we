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
ENV ASPNETCORE_HTTP_PORTS=3000 \
    ASPNETCORE_ENVIRONMENT=Production \
    HOME=/app/data
COPY --from=publish /publish/ ./
COPY LICENSE THIRD-PARTY-NOTICES ./
RUN mkdir -p /app/data && chown "$APP_UID:$APP_UID" /app/data
USER $APP_UID
VOLUME ["/app/data"]
EXPOSE 3000
HEALTHCHECK --interval=10s --timeout=4s --start-period=30s --retries=5 \
    CMD ["dotnet", "EsWe.Service.dll", "--health-probe"]
ENTRYPOINT ["dotnet", "EsWe.Service.dll"]
