# syntax=docker/dockerfile:1
# Multi-stage build producing two images from one source tree:
#   --target app       ASP.NET Core API serving the built SPA (one origin, one container)
#   --target migrator  EF Core migration bundle, run once per deploy before the app starts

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
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS migrator
COPY --from=build /out/efbundle /efbundle
USER $APP_UID
ENTRYPOINT ["/efbundle"]

# ---- App image ---------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS app
WORKDIR /app
COPY --from=build /out/app ./
COPY --from=web /web/dist ./wwwroot
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "SnapFix.Api.dll"]
