# Frontend unit-test runner.
#
# Runs `npm run test:unit` (Angular 22 + Vitest browser mode via Playwright chromium)
# inside a container, so the CI agent needs NO local Node/npm or a system browser.
#
# Base = node bookworm (not alpine): Playwright's `install --with-deps` resolves its
# shared libs via apt, which is reliable on Debian but flaky on Alpine.
#
# Build context = repo root.
# Pinned: Angular 22 needs Node >=22.22.3; a floating 22-bookworm from a stale cache can be older.
FROM node:22.24-bookworm

WORKDIR /app

# Deps first (cached layer). Use `npm install` (not `npm ci`) so an out-of-sync
# package-lock.json can't fail the build — same deliberate choice as docker/e2e.*.Dockerfile.
COPY src/frontend/netjournal-app/package.json src/frontend/netjournal-app/package-lock.json ./
RUN npm install --no-audit --no-fund

# App source. node_modules is .dockerignored, so the install layer stays cached.
COPY src/frontend/netjournal-app/ ./

# Install chromium for the playwright version the app resolved, so a caret bump in
# package.json can't leave a stale or missing browser executable at run time.
RUN npx playwright install --with-deps chromium

# No TTY in CI -> Vitest/Playwright run chromium headless by default.
CMD ["npm", "run", "test:unit"]
