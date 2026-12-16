FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj files and restore dependencies
COPY src/backend/NetJournal.Market/NetJournal.Market.csproj src/backend/NetJournal.Market/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Market/NetJournal.Market.csproj

# Copy source code and build
COPY src/backend/NetJournal.Market/ src/backend/NetJournal.Market/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Market
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER app
# MARKET__RUNMODE selects the workload (api | collect | articles) — one image, three uses.
ENTRYPOINT ["dotnet", "NetJournal.Market.dll"]