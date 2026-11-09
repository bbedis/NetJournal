# E2E runner — full-flow Playwright test.
# Build context = repo root.
#
# The MCR Playwright image ships a pinned Playwright release's browsers + OS libs.
# The @playwright/test version MUST equal the image version, or npm installs a
# release whose browser build the image does not carry and the run dies with
# "Executable doesn't exist .../chrome-headless-shell" — the 1.64.1 -> 1.65.0
# drift that took the suite down. The version is a single build ARG that drives the
# image tag, and a post-install guard fails the build if package.json ever drifts
# from it, so a future @playwright/test bump surfaces at BUILD time, not as a flaky
# run. To upgrade: bump PLAYWRIGHT_VERSION below AND @playwright/test in
# tests/e2e/package.json (and its lockfile) to the SAME value, then run
# scripts/verify-playwright-version.sh before building.
ARG PLAYWRIGHT_VERSION=1.64.1
FROM mcr.microsoft.com/playwright:v${PLAYWRIGHT_VERSION}-noble
# A global ARG (before FROM) is out of scope inside the stage; re-declare it so
# the post-install guard can compare the installed package against the image version.
ARG PLAYWRIGHT_VERSION=1.64.1

WORKDIR /tests

# Copy only the manifest (exact-pinned @playwright/test). A fresh lock is written
# in-image, so the repo's out-of-sync lockfile can't fail the build.
COPY tests/e2e/package.json ./
RUN npm install --no-audit --no-fund

# Fail fast on version drift: the image ships the browser build for
# PLAYWRIGHT_VERSION; if @playwright/test in package.json resolved to a different
# release, its browser executable is absent. Assert equality here so the mismatch
# surfaces in the build log (and CI) instead of hanging the e2e run.
RUN INSTALLED=$(node -p "require('@playwright/test/package.json').version") \
    && echo "Playwright: package=$INSTALLED  image=v$PLAYWRIGHT_VERSION" \
    && test "$INSTALLED" = "$PLAYWRIGHT_VERSION" || \
    { echo "PLAYWRIGHT VERSION DRIFT: package=$INSTALLED image=v$PLAYWRIGHT_VERSION. Bump PLAYWRIGHT_VERSION and @playwright/test in tests/e2e/package.json together."; exit 1; }

CMD ["npx", "playwright", "test"]
