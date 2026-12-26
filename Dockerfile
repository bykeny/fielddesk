FROM node:22-slim AS web
WORKDIR /web
# Install first, so changing code does not download the packages again.
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo

# Restore first, so changing code does not download the packages again.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/FieldDesk.Api/FieldDesk.Api.csproj src/FieldDesk.Api/
RUN dotnet restore src/FieldDesk.Api

COPY src/ src/
RUN dotnet publish src/FieldDesk.Api --no-restore -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# The API serves these files, so the app and the API have the same address.
COPY --from=web /web/dist wwwroot/
# The base image defines this non-root user and listens on port 8080.
USER $APP_UID
ENTRYPOINT ["dotnet", "FieldDesk.Api.dll"]
