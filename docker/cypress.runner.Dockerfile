# Cypress e2e runner — cypress/included bundles Electron + all system deps,
# so `cypress run` is headless: no Chrome, no display needed on the server/CI.
# Pinned to the patch the lockfile resolves to (^16.2.1). If Docker Hub reports
# "manifest unknown", fall back to the major float `cypress/included:16`.
FROM cypress/included:16.2.1

WORKDIR /app
# Install the app's dependencies so the Cypress TS preprocessor (ts-loader) can
# resolve the `cypress` types when transpiling the .cy.ts specs. The bundled
# cypress binary alone provides no resolvable node_modules for /app.
COPY src/frontend/netjournal-app/package*.json ./
RUN npm ci --no-audit --no-fund
COPY src/frontend/netjournal-app/cypress ./cypress
COPY src/frontend/netjournal-app/cypress.config.ts ./cypress.config.ts

# baseUrl comes from the environment (see docker-compose.e2e.yml); defaults to local.
CMD ["sh", "-c", "cypress run --browser electron --config baseUrl=${CYPRESS_BASE_URL:-http://localhost:4200}"]
