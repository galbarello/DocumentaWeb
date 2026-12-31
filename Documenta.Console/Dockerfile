# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:10.0-noble AS build
WORKDIR /src

COPY .editorconfig Directory.Build.props Directory.Packages.props ./
COPY Documenta.Infrastructure/Documenta.Infrastructure.csproj Documenta.Infrastructure/
COPY Documenta.Console/Documenta.Console.csproj Documenta.Console/

RUN dotnet restore Documenta.Console/Documenta.Console.csproj

COPY Documenta.Infrastructure/ Documenta.Infrastructure/
COPY Documenta.Console/ Documenta.Console/

RUN dotnet publish Documenta.Console/Documenta.Console.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0-noble-chiseled AS final
WORKDIR /app

COPY --from=build /app/publish .

USER 1654

HEALTHCHECK NONE

ENTRYPOINT ["dotnet", "Documenta.Console.dll"]
