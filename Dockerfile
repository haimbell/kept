# One image serves the API and the built web app. `migrate` as the command runs migrations and exits.

FROM node:26-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS api
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props Kept.slnx ./
COPY src/Kept.Core/Kept.Core.csproj src/Kept.Core/
COPY src/Kept.Infrastructure/Kept.Infrastructure.csproj src/Kept.Infrastructure/
COPY src/Kept.Api/Kept.Api.csproj src/Kept.Api/
RUN dotnet restore src/Kept.Api/Kept.Api.csproj
COPY src/ src/
RUN dotnet publish src/Kept.Api/Kept.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=api /app ./
COPY --from=web /web/dist ./wwwroot
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Kept.Api.dll"]
