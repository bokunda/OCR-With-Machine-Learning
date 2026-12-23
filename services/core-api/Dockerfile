FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY services/core-api/src/GlyphLedger.Domain/GlyphLedger.Domain.csproj services/core-api/src/GlyphLedger.Domain/
COPY services/core-api/src/GlyphLedger.Application/GlyphLedger.Application.csproj services/core-api/src/GlyphLedger.Application/
COPY services/core-api/src/GlyphLedger.Infrastructure/GlyphLedger.Infrastructure.csproj services/core-api/src/GlyphLedger.Infrastructure/
COPY services/core-api/src/GlyphLedger.Api/GlyphLedger.Api.csproj services/core-api/src/GlyphLedger.Api/

RUN dotnet restore services/core-api/src/GlyphLedger.Api/GlyphLedger.Api.csproj

COPY services/core-api/src/ services/core-api/src/

RUN dotnet publish services/core-api/src/GlyphLedger.Api/GlyphLedger.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends \
    curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /app/storage /app/sample-documents

COPY --from=build /app/publish ./
COPY sample-documents/ /app/sample-documents/

ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production

EXPOSE 8080

ENTRYPOINT ["dotnet", "GlyphLedger.Api.dll"]
