FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json .editorconfig Directory.Build.props Directory.Packages.props ./
COPY shared ./shared
COPY services/SyncDev.Intelligence ./services/SyncDev.Intelligence
RUN dotnet restore services/SyncDev.Intelligence/SyncDev.Intelligence.csproj --locked-mode
RUN dotnet publish services/SyncDev.Intelligence/SyncDev.Intelligence.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "SyncDev.Intelligence.dll"]
