# Cypress e2e — serve the built Angular app as static assets.
# Build context = repo root. The specs mock /api via cy.intercept, so no backend needed.
FROM node:22-alpine AS build
WORKDIR /app
COPY src/frontend/netjournal-app/package*.json ./
RUN npm ci --no-audit --no-fund
COPY src/frontend/netjournal-app/ ./
RUN npm run build

# Static serve. -s => SPA fallback so client routes like /search resolve to index.html.
FROM node:22-alpine
WORKDIR /app
RUN npm install -g serve@14
COPY --from=build /app/dist/netjournal-app/browser /app/dist
EXPOSE 4200
CMD ["sh", "-c", "serve -s /app/dist -l 4200"]
