FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Coaequo.Modules/Coaequo.Modules.csproj src/Coaequo.Modules/packages.lock.json src/Coaequo.Modules/
COPY src/Coaequo.Worker/Coaequo.Worker.csproj src/Coaequo.Worker/packages.lock.json src/Coaequo.Worker/
RUN dotnet restore src/Coaequo.Worker/Coaequo.Worker.csproj --locked-mode
COPY src/Coaequo.Modules/ src/Coaequo.Modules/
COPY src/Coaequo.Worker/ src/Coaequo.Worker/
RUN dotnet publish src/Coaequo.Worker/Coaequo.Worker.csproj -c Release --no-restore -p:UseAppHost=false -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_HTTP_PORTS=5082
USER $APP_UID
EXPOSE 5082
ENTRYPOINT ["dotnet", "Coaequo.Worker.dll"]
