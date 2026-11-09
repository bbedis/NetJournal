FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/backend/NetJournal.Search/NetJournal.Search.csproj src/backend/NetJournal.Search/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Search/NetJournal.Search.csproj

COPY src/backend/NetJournal.Search/ src/backend/NetJournal.Search/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Search
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
# curl is needed for Docker health checks in compose
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
COPY --from=build /app .
# Kestrel binds its default :5000 unless ASPNETCORE_URLS is set; nginx + the e2e
# runner + k8s (21-search.yaml) all target :8080, so bind it explicitly.
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "NetJournal.Search.dll"]
