# Build context: repository root (docker compose sets it).
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY building-blocks/Marketplace.Contracts/Marketplace.Contracts.csproj building-blocks/Marketplace.Contracts/
COPY building-blocks/Marketplace.BuildingBlocks/Marketplace.BuildingBlocks.csproj building-blocks/Marketplace.BuildingBlocks/
COPY services/catalog/Catalog.Api/Catalog.Api.csproj services/catalog/Catalog.Api/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages,sharing=locked dotnet restore services/catalog/Catalog.Api/Catalog.Api.csproj
COPY building-blocks/ building-blocks/
COPY services/catalog/Catalog.Api/ services/catalog/Catalog.Api/
RUN --mount=type=cache,id=nuget,target=/root/.nuget/packages,sharing=locked dotnet publish services/catalog/Catalog.Api/Catalog.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Catalog.Api.dll"]
