FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy csproj files and restore dependencies
COPY src/backend/NetJournal.Search/NetJournal.Search.csproj src/backend/NetJournal.Search/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Search/NetJournal.Search.csproj

# Copy source code and build
COPY src/backend/NetJournal.Search/ src/backend/NetJournal.Search/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Search
RUN dotnet publish -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "NetJournal.Search.dll"]
