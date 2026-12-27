FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj files and restore dependencies
COPY src/backend/NetJournal.Collector/NetJournal.Collector.csproj src/backend/NetJournal.Collector/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Collector/NetJournal.Collector.csproj

# Copy source code and build
COPY src/backend/NetJournal.Collector/ src/backend/NetJournal.Collector/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Collector
RUN dotnet publish -c Release -o /app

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
ENTRYPOINT ["dotnet", "NetJournal.Collector.dll"]
