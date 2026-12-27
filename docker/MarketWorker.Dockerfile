FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj files and restore dependencies
COPY src/backend/NetJournal.Market.Worker/NetJournal.Market.Worker.csproj src/backend/NetJournal.Market.Worker/
COPY src/backend/NetJournal.Market.Core/NetJournal.Market.Core.csproj src/backend/NetJournal.Market.Core/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Market.Worker/NetJournal.Market.Worker.csproj

# Copy source code and build
COPY src/backend/NetJournal.Market.Worker/ src/backend/NetJournal.Market.Worker/
COPY src/backend/NetJournal.Market.Core/ src/backend/NetJournal.Market.Core/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Market.Worker
RUN dotnet publish -c Release -o /app

# aspnet base, like the other workers: NetJournal.Shared references Serilog.AspNetCore, which
# carries a FrameworkReference to Microsoft.AspNetCore.App, so every consumer needs that shared
# framework even though the worker never serves HTTP.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# curl is needed for the compose healthcheck; it has to be installed before USER app because
# apt-get will not run as the non-root user.
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
# Kestrel binds its default :5000 unless ASPNETCORE_URLS is set. The compose healthcheck
# curls :8080, so bind it explicitly instead of depending on a base-image default.
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080
USER app
# MARKET__RUNMODE selects the pipeline (collect | articles | backfill); collect is the default.
ENTRYPOINT ["dotnet", "NetJournal.Market.Worker.dll"]