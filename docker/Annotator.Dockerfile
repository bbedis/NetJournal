FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/backend/NetJournal.Annotator/NetJournal.Annotator.csproj src/backend/NetJournal.Annotator/
COPY src/backend/NetJournal.Shared/NetJournal.Shared.csproj src/backend/NetJournal.Shared/
RUN dotnet restore src/backend/NetJournal.Annotator/NetJournal.Annotator.csproj

COPY src/backend/NetJournal.Annotator/ src/backend/NetJournal.Annotator/
COPY src/backend/NetJournal.Shared/ src/backend/NetJournal.Shared/
WORKDIR /src/src/backend/NetJournal.Annotator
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
ENTRYPOINT ["dotnet", "NetJournal.Annotator.dll"]
