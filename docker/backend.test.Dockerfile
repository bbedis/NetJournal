# Backend test runner.
#
# Runs the FULL NetJournal.sln xUnit suite (unit + integration) inside a .NET 10 SDK
# container, so the CI agent needs NO local .NET SDK / test tooling installed.
#
# The *.Integration.Tests use Testcontainers, which start Postgres / RabbitMQ / OpenSearch
# as sibling containers through the HOST Docker daemon. The service that runs this image
# MUST therefore mount the host socket (see docker-compose.test.yml -> backend-test):
#     - /var/run/docker.sock:/var/run/docker.sock   (DOCKER_HOST=unix:///var/run/docker.sock)
# Without it the integration tests can't reach a daemon and fail to start their containers.
#
# Build context = repo root. Restore runs at build time; the test run is the CMD so
# `docker compose run --rm backend-test` propagates the xUnit exit code and auto-cleans.
# The image is run as root (no USER directive), which is required to talk to the mounted
# Docker socket.
FROM mcr.microsoft.com/dotnet/sdk:10.0

WORKDIR /src

# .dockerignore keeps bin/obj/node_modules/dist/.angular/.git out of the context.
COPY src/backend/ ./src/backend/

# Restore the whole solution in one pass: the test projects reference their siblings via
# ..\..\, so every referenced csproj must be present before restore.
RUN dotnet restore src/backend/NetJournal.sln

# Test run is the entrypoint so CI `run`s it and gets the real exit code.
CMD ["dotnet", "test", "src/backend/NetJournal.sln", "-c", "Release", "--no-restore"]
