FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Coaequo.TargetSimulator/Coaequo.TargetSimulator.csproj src/Coaequo.TargetSimulator/packages.lock.json src/Coaequo.TargetSimulator/
RUN dotnet restore src/Coaequo.TargetSimulator/Coaequo.TargetSimulator.csproj --locked-mode
COPY src/Coaequo.TargetSimulator/ src/Coaequo.TargetSimulator/
RUN dotnet publish src/Coaequo.TargetSimulator/Coaequo.TargetSimulator.csproj -c Release --no-restore -p:UseAppHost=false -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_HTTP_PORTS=5081
USER $APP_UID
EXPOSE 5081
ENTRYPOINT ["dotnet", "Coaequo.TargetSimulator.dll"]
