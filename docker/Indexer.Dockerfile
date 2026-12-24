FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/backend/NetJournal.Indexer/NetJournal.Indexer.csproj src/backend/NetJournal.Indexer/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Indexer/NetJournal.Indexer.csproj

COPY src/backend/NetJournal.Indexer/ src/backend/NetJournal.Indexer/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Indexer
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
USER app
ENTRYPOINT ["dotnet", "NetJournal.Indexer.dll"]