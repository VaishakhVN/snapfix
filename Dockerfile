# syntax=docker/dockerfile:1
# Multi-stage build producing two images from one source tree:
#   --target app       ASP.NET Core API serving the built SPA (one origin, one container)
#   --target migrator  EF Core migration bundle, run once per deploy before the app starts
#   --target backup    the tool image: backups and restores (scripts/backup, ADR 0015) and HTTPS certificates
#                      (scripts/https, ADR 0016)

# The API's user in the ASP.NET image ($APP_UID). The app stage checks it, and the backup tool needs it for /photos.
ARG SNAPFIX_APP_UID=1654

# ---- SPA ---------------------------------------------------------------------------------
FROM node:24-bookworm-slim AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-fund --no-audit
COPY web/ ./
RUN npm run build

# ---- .NET build --------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig dotnet-tools.json ./
COPY src/SnapFix.Api/SnapFix.Api.csproj src/SnapFix.Api/
RUN dotnet restore src/SnapFix.Api/SnapFix.Api.csproj && dotnet tool restore
COPY src/ src/
RUN dotnet publish src/SnapFix.Api/SnapFix.Api.csproj -c Release -o /out/app --no-restore
RUN dotnet ef migrations bundle --project src/SnapFix.Api/SnapFix.Api.csproj --configuration Release -o /out/efbundle

# ---- Migrator image ----------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS migrator
COPY --from=build /out/efbundle /efbundle
USER $APP_UID
ENTRYPOINT ["/efbundle"]

# ---- App image ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS app
ARG SNAPFIX_APP_UID
WORKDIR /app
COPY --from=build /out/app ./
COPY --from=web /web/dist ./wwwroot
# Data Protection keys (sign-ins) and photos (ADR 0022), each on a volume in production. A new volume takes its
# directory's owner and mode: the API's user alone. The backup tool gives /photos the same owner (SNAPFIX_APP_UID).
RUN test "$APP_UID" = "$SNAPFIX_APP_UID" \
 && mkdir -p /var/lib/snapfix/keys /var/lib/snapfix/photos \
 && chown "$APP_UID" /var/lib/snapfix/keys /var/lib/snapfix/photos \
 && chmod 0700 /var/lib/snapfix/photos
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "SnapFix.Api.dll"]

# ---- Backup tool -------------------------------------------------------------------------
# pg_dump and pg_restore of the same major version as the server, age from Debian's own packages, and the list of
# migrations this version knows, so that a restore can refuse a backup from a newer version.
FROM postgres:17-bookworm AS backup
ARG SNAPFIX_APP_UID
RUN apt-get update \
 && apt-get install -y --no-install-recommends age openssl tini \
 && rm -rf /var/lib/apt/lists/*
COPY src/SnapFix.Api/Infrastructure/Persistence/Migrations/ /tmp/migrations/
RUN mkdir -p /usr/local/share/snapfix /usr/local/lib/snapfix \
 && ls /tmp/migrations | sed -nE 's/^([0-9]{14}_[A-Za-z0-9]+)\.cs$/\1/p' | sort > /usr/local/share/snapfix/migrations.txt \
 && test -s /usr/local/share/snapfix/migrations.txt \
 && rm -rf /tmp/migrations
# The photo volume's mount point, owned as in the API's image: a volume that this tool creates first stays the API's.
RUN mkdir -p /photos && chown "$SNAPFIX_APP_UID:$SNAPFIX_APP_UID" /photos && chmod 0700 /photos
COPY --chmod=0755 scripts/backup/snapfix-backup.sh /usr/local/bin/snapfix-backup
COPY --chmod=0755 scripts/backup/entry.sh /usr/local/lib/snapfix/entry.sh
COPY --chmod=0755 scripts/https/snapfix-cert.sh /usr/local/bin/snapfix-cert
# tini, with -g, passes Ctrl+C and stop signals to the whole tool (pg_restore, age, tar), so that it ends promptly.
ENTRYPOINT ["tini", "-g", "--", "snapfix-backup"]
