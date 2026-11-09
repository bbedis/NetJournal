# E2E test runner — Playwright with Chromium
FROM node:22-slim

WORKDIR /tests
COPY tests/e2e/package.json tests/e2e/package-lock.json ./
RUN npm install

# Install Chromium AFTER npm install so the local @playwright/test version drives the
# browser revision — installing before npm install fetches the latest Playwright via npx
# and leaves a mismatched chromium at runtime ("Executable doesn't exist").
RUN npx playwright install --with-deps chromium

COPY tests/e2e/playwright.config.ts ./
COPY tests/e2e/full-flow.spec.ts ./

CMD ["npx", "playwright", "test", "--reporter=list"]

