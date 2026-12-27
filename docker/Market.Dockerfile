FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj files and restore dependencies
COPY src/backend/NetJournal.Market/NetJournal.Market.csproj src/backend/NetJournal.Market/
COPY src/backend/NetJournal.Market.Core/NetJournal.Market.Core.csproj src/backend/NetJournal.Market.Core/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Market/NetJournal.Market.csproj

# Copy source code and build
COPY src/backend/NetJournal.Market/ src/backend/NetJournal.Market/
COPY src/backend/NetJournal.Market.Core/ src/backend/NetJournal.Market.Core/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Market
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# curl is needed for Docker health checks in compose (same reason as Search.Dockerfile).
# It has to be installed before USER app — apt-get will not run as the non-root user.
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
# Kestrel binds its default :5000 unless ASPNETCORE_URLS is set, but compose publishes "5001:8080"
# (what netjournal-market-admin/src/environments/environment.ts points at) and the healthcheck
# curls :8080. Without this the mapping and the probe both target a port nothing listens on.
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080
USER app
# API only. The pipelines (collect | articles | backfill) live in MarketWorker.Dockerfile.
ENTRYPOINT ["dotnet", "NetJournal.Market.dll"]