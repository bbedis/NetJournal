FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj files and restore dependencies
COPY backend/NetJournal.Search/NetJournal.Search.csproj backend/NetJournal.Search/
COPY backend/NetJournal.Shared/NetJournal.Shared.csproj backend/NetJournal.Shared/
RUN dotnet restore backend/NetJournal.Search/NetJournal.Search.csproj

# Copy source code and build
COPY backend/NetJournal.Search/ backend/NetJournal.Search/
COPY backend/NetJournal.Shared/ backend/NetJournal.Shared/
WORKDIR /src/backend/NetJournal.Search
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
ENTRYPOINT ["dotnet", "NetJournal.Search.dll"]
