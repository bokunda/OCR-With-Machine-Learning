FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY services/core-api/src/DocuMind.Domain/DocuMind.Domain.csproj services/core-api/src/DocuMind.Domain/
COPY services/core-api/src/DocuMind.Application/DocuMind.Application.csproj services/core-api/src/DocuMind.Application/
COPY services/core-api/src/DocuMind.Infrastructure/DocuMind.Infrastructure.csproj services/core-api/src/DocuMind.Infrastructure/
COPY services/core-api/src/DocuMind.Api/DocuMind.Api.csproj services/core-api/src/DocuMind.Api/

RUN dotnet restore services/core-api/src/DocuMind.Api/DocuMind.Api.csproj

COPY services/core-api/src/ services/core-api/src/

RUN dotnet publish services/core-api/src/DocuMind.Api/DocuMind.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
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

ENTRYPOINT ["dotnet", "DocuMind.Api.dll"]
