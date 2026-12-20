# DevEcho: mock server plus its management UI, in one image. Build from the repository root:
#   docker build -f DevEcho.Server/Dockerfile -t devecho .
# Mocks are served on every path; the UI and its API live under ${DevEcho__AdminPath} (default /admin).

# 1. Web UI (React + Radix). Vite writes the build to ../DevEcho.Server/wwwroot.
FROM node:22-alpine AS web
WORKDIR /src/DevEcho.Web
COPY DevEcho.Web/package.json DevEcho.Web/package-lock.json ./
RUN npm ci
COPY DevEcho.Web/ ./
# The in-app Guides are built from the Markdown in docs/guides.
COPY docs/ /src/docs/
RUN npm run build

# 2. API server.
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY DevEcho.Server/DevEcho.Server.csproj DevEcho.Server/
RUN dotnet restore DevEcho.Server/DevEcho.Server.csproj
COPY DevEcho.Server/ DevEcho.Server/
# Ready-made flow templates ("New from template" on the Flows page); the project copies them beside the app as seeds/.
COPY seeds/ seeds/
COPY --from=web /src/DevEcho.Server/wwwroot DevEcho.Server/wwwroot
RUN dotnet publish DevEcho.Server/DevEcho.Server.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DevEcho__AdminPath=/admin \
    DevEcho__RedirectRootToAdmin=true \
    DevEcho__DatabasePath=/data/devecho.db \
    DevEcho__FixturesPath=/data/fixtures \
    DevEcho__HistoryRetention=7.00:00:00 \
    DevEcho__HistoryCleanupInterval=01:00:00 \
    DevEcho__Smtp__Port=2525 \
    DevEcho__HttpProxy__Port=8888 \
    DevEcho__TemplatesPath=/app/seeds

USER root
RUN mkdir -p /data/fixtures && chown -R $APP_UID /data
USER $APP_UID
VOLUME /data
# 8080: mocks, admin UI and API. 2525: the SMTP inbox. 8888: the debugging HTTP proxy (Traffic page).
EXPOSE 8080 2525 8888

COPY --from=build /app/publish .

# The image has no curl, so the app checks itself: --healthcheck asks {admin}/health/ready and exits 0 or 1.
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["dotnet", "DevEcho.Server.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DevEcho.Server.dll"]
