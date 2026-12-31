FROM node:24.16.0-bookworm-slim AS web-build
WORKDIR /web
COPY web/package*.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Coaequo.Modules/Coaequo.Modules.csproj src/Coaequo.Modules/packages.lock.json src/Coaequo.Modules/
COPY src/Coaequo.Api/Coaequo.Api.csproj src/Coaequo.Api/packages.lock.json src/Coaequo.Api/
RUN dotnet restore src/Coaequo.Api/Coaequo.Api.csproj --locked-mode
COPY src/Coaequo.Modules/ src/Coaequo.Modules/
COPY src/Coaequo.Api/ src/Coaequo.Api/
RUN dotnet publish src/Coaequo.Api/Coaequo.Api.csproj -c Release --no-restore -p:UseAppHost=false -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /out/ ./
COPY --from=web-build /web/dist/coaequo/browser/ ./wwwroot/
ENV ASPNETCORE_HTTP_PORTS=5080
USER $APP_UID
EXPOSE 5080
ENTRYPOINT ["dotnet", "Coaequo.Api.dll"]
