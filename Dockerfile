# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore in its own layer, so that a code change does not download packages again.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Claims.Domain/Claims.Domain.csproj src/Claims.Domain/
COPY src/Claims.Application/Claims.Application.csproj src/Claims.Application/
COPY src/Claims.Infrastructure/Claims.Infrastructure.csproj src/Claims.Infrastructure/
COPY src/Claims.API/Claims.API.csproj src/Claims.API/
RUN dotnet restore src/Claims.API/Claims.API.csproj

COPY src/ src/
RUN dotnet publish src/Claims.API/Claims.API.csproj -c Release --no-restore -o /app -p:UseAppHost=false

# Chiseled image: no shell and no package manager, and it runs as a non-root user.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS runtime
WORKDIR /app
COPY --from=build /app .

# 8080 serves the API. 9090 serves /metrics and must stay inside the cluster.
ENV ASPNETCORE_HTTP_PORTS="8080;9090" \
    Observability__MetricsPort=9090
EXPOSE 8080 9090
USER $APP_UID
ENTRYPOINT ["dotnet", "Claims.API.dll"]
