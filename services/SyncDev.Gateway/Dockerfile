FROM node:20-alpine AS frontend
WORKDIR /web
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY index.html vite.config.js tailwind.config.js postcss.config.js ./
COPY public ./public
COPY src ./src
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json .editorconfig Directory.Build.props Directory.Packages.props ./
COPY shared ./shared
COPY services/SyncDev.Gateway ./services/SyncDev.Gateway
RUN dotnet restore services/SyncDev.Gateway/SyncDev.Gateway.csproj --locked-mode
RUN dotnet publish services/SyncDev.Gateway/SyncDev.Gateway.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER app
COPY --from=build /app/publish .
COPY --from=frontend /web/services/SyncDev.Gateway/wwwroot ./wwwroot
ENTRYPOINT ["dotnet", "SyncDev.Gateway.dll"]
