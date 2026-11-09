# E2E runner for the FULL production simulation.
# Runs ALL *.spec.ts (LLM preflight + full-flow pipeline). Build context = repo root.
#
# The MCR Playwright image ships a pinned release's browser build; @playwright/test in
# package.json MUST equal the image tag, or the browser executable is missing at runtime.
# Bump PLAYWRIGHT_VERSION here AND @playwright/test in tests/e2e/package.json together,
# then run scripts/verify-playwright-version.sh before building.
ARG PLAYWRIGHT_VERSION=1.64.1
FROM mcr.microsoft.com/playwright:v${PLAYWRIGHT_VERSION}-noble

ARG PLAYWRIGHT_VERSION=1.64.1

WORKDIR /tests

# Copy only the manifest, then install — a fresh lock is written in-image so the repo's
# out-of-sync lockfile can't fail the build.
COPY tests/e2e/package.json ./
RUN npm install --no-audit --no-fund

# Fail fast on version drift.
RUN INSTALLED=$(node -p "require('@playwright/test/package.json').version") \
    && echo "Playwright: package=$INSTALLED  image=v$PLAYWRIGHT_VERSION" \
    && test "$INSTALLED" = "$PLAYWRIGHT_VERSION" || \
    { echo "PLAYWRIGHT VERSION DRIFT: package=$INSTALLED image=v$PLAYWRIGHT_VERSION. Bump PLAYWRIGHT_VERSION and @playwright/test in tests/e2e/package.json together."; exit 1; }

# Copy the config + every spec (llm-smoke preflight + full-flow pipeline).
COPY tests/e2e/playwright.config.ts ./
COPY tests/e2e/*.spec.ts ./

CMD ["npx", "playwright", "test", "--reporter=list"]
