# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /src

# Copy build props and project manifests first for optimal Docker layer caching
COPY .editorconfig Directory.Build.props Directory.Packages.props ./
COPY Documenta.Infrastructure/Documenta.Infrastructure.csproj Documenta.Infrastructure/
COPY Documenta.Domain/Documenta.Domain.csproj Documenta.Domain/
COPY Documenta.Web/Documenta.Web.csproj Documenta.Web/

RUN dotnet restore Documenta.Web/Documenta.Web.csproj

# Copy source and publish
COPY Documenta.Infrastructure/ Documenta.Infrastructure/
COPY Documenta.Domain/ Documenta.Domain/
COPY Documenta.Web/ Documenta.Web/

RUN dotnet publish Documenta.Web/Documenta.Web.csproj \
    --configuration Release \
    --output /app/publish \
    /p:UseAppHost=false

# Minimal, non-root, distroless runtime image (runs as UID 1654 'app')
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled AS final
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_ENVIRONMENT=Production

EXPOSE 8080

COPY --from=build /app/publish .

USER 1654

HEALTHCHECK --interval=30s --timeout=5s --start-period=10s --retries=3 \
    CMD ["dotnet", "Documenta.Web.dll", "--healthcheck"]

ENTRYPOINT ["dotnet", "Documenta.Web.dll"]
