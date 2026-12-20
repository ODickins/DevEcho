# DevEcho: mock server plus its management UI, in one image. Build from the repository root:
#   docker build -f DevEcho.Server/Dockerfile -t devecho .
# Mocks are served on every path; the UI and its API live under ${DevEcho__AdminPath} (default /admin).

# 1. Web UI (React + Radix). Vite writes the build to ../DevEcho.Server/wwwroot.
# The web UI and the .NET build run on the build machine's own platform (no emulation); dotnet publish
# cross-targets the image's architecture, so one build makes linux/amd64 and linux/arm64 images quickly.
FROM --platform=$BUILDPLATFORM node:22-alpine AS web
WORKDIR /src/DevEcho.Web
COPY DevEcho.Web/package.json DevEcho.Web/package-lock.json ./
RUN npm ci
COPY DevEcho.Web/ ./
# The in-app Guides are built from the Markdown in docs/guides.
COPY docs/ /src/docs/
RUN npm run build

# 2. API server.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY DevEcho.Server/DevEcho.Server.csproj DevEcho.Server/
RUN dotnet restore DevEcho.Server/DevEcho.Server.csproj -a $TARGETARCH
COPY DevEcho.Server/ DevEcho.Server/
# Ready-made flow templates ("New from template" on the Flows page); the project copies them beside the app as seeds/.
COPY seeds/ seeds/
COPY --from=web /src/DevEcho.Server/wwwroot DevEcho.Server/wwwroot
RUN dotnet publish DevEcho.Server/DevEcho.Server.csproj -c Release -a $TARGETARCH --self-contained false -o /app/publish --no-restore
# The data folder, made here because the final image has no shell to run mkdir in.
RUN mkdir -p /data-skeleton/fixtures

# 3. Runtime: Ubuntu chiseled ("distroless") ASP.NET image. No shell, no package manager, no setuid binaries,
#    and it runs as the non-root "app" user (1654). "-extra" adds ICU and time zone data, which Fake data's
#    locales and date formatting need.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS final
WORKDIR /app

LABEL org.opencontainers.image.title="DevEcho" \
      org.opencontainers.image.description="Mock HTTP server, SMTP inbox and debugging proxy for development, with a web UI." \
      org.opencontainers.image.source="https://github.com/ODickins/DevEcho" \
      org.opencontainers.image.licenses="MIT"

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

# OpenTelemetry .NET auto-instrumentation, when the OpenTelemetry Operator injects it (these do nothing without it):
# export our own spans ("DevEcho") and MailKit's next to ASP.NET Core, HttpClient and EF Core, and write its logs to
# /tmp, because the default /var/log/opentelemetry/dotnet is on the read-only root filesystem.
# Setting either in the Instrumentation resource or the pod's env replaces these.
ENV OTEL_DOTNET_AUTO_TRACES_ADDITIONAL_SOURCES=DevEcho,MailKit.Net.SmtpClient \
    OTEL_DOTNET_AUTO_LOG_DIRECTORY=/tmp/otel-dotnet-auto

# The app writes only to /data (and /tmp), so the container can run with a read-only root filesystem.
COPY --from=build --chown=1654:1654 /data-skeleton /data
USER 1654:1654
VOLUME /data
# 8080: mocks, admin UI and API. 2525: the SMTP inbox. 8888: the debugging HTTP proxy (Traffic page).
EXPOSE 8080 2525 8888

# Root owns the app files, so the app user can't change its own code.
COPY --from=build --chown=0:0 /app/publish .

# The image has no curl, so the app checks itself: --healthcheck asks {admin}/health/ready and exits 0 or 1.
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["dotnet", "DevEcho.Server.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "DevEcho.Server.dll"]
