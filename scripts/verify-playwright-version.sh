#!/usr/bin/env bash
# Assert the Playwright version is identical across every place it lives:
#   - tests/e2e/package.json        (the @playwright/test dependency)
#   - tests/e2e/package-lock.json   (the resolved dependency)
#   - docker/e2e.runner.Dockerfile  (ARG PLAYWRIGHT_VERSION -> image tag)
#
# The MCR Playwright image ships the browser build for ITS version; a mismatched
# @playwright/test pulls a browser the image lacks, and the e2e run dies with
# "Executable doesn't exist .../chrome-headless-shell". This check runs that drift
# out BEFORE a build/run so a future @playwright/test bump on npm can't silently
# break the suite. Wire it into CI (E2E-Full preflight) and pre-commit.
#
# Usage: scripts/verify-playwright-version.sh   (exit 0 = aligned, 1 = drift)
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
pkg="$root/tests/e2e/package.json"
lock="$root/tests/e2e/package-lock.json"
dockerfile="$root/docker/e2e.runner.Dockerfile"

# Tolerate both exact ("1.64.1") and caret ("^1.64.1") spellings; report the digits.
first_version() { grep -oE '[0-9]+\.[0-9]+\.[0-9]+' <<<"$1" | head -1; }

pkg_ver=$(first_version "$(grep -oE '"@playwright/test"[[:space:]]*:[[:space:]]*"[^"]+"' "$pkg" | head -1)")
lock_ver=$(first_version "$(grep -oE '"@playwright/test"[[:space:]]*:[[:space:]]*"[^"]+"' "$lock" | head -1)")
arg_ver=$(first_version "$(grep -oE 'ARG[[:space:]]+PLAYWRIGHT_VERSION=[0-9]+\.[0-9]+\.[0-9]+' "$dockerfile" | head -1)")

echo "Playwright versions:"
echo "  package.json        : ${pkg_ver:-<none>}"
echo "  package-lock.json   : ${lock_ver:-<none>}"
echo "  Dockerfile ARG      : ${arg_ver:-<none>}"

fail=0
if [ -z "$pkg_ver" ] || [ -z "$lock_ver" ] || [ -z "$arg_ver" ]; then
  echo "ERROR: a Playwright version could not be resolved — a source is missing the pin." >&2
  fail=1
fi
if [ -n "$pkg_ver" ] && [ -n "$arg_ver" ] && [ "$pkg_ver" != "$arg_ver" ]; then
  echo "ERROR: version drift — package.json ($pkg_ver) != Dockerfile ARG ($arg_ver)." >&2
  echo "       Bump them together (and the image tag follows ARG automatically)." >&2
  fail=1
fi
if [ -n "$pkg_ver" ] && [ -n "$lock_ver" ] && [ "$pkg_ver" != "$lock_ver" ]; then
  echo "ERROR: version drift — package.json ($pkg_ver) != package-lock.json ($lock_ver)." >&2
  echo "       Re-run 'npm install' in tests/e2e to sync the lockfile." >&2
  fail=1
fi

if [ "$fail" -ne 0 ]; then
  echo "Playwright version is NOT aligned everywhere." >&2
  exit 1
fi

echo "OK: Playwright version aligned everywhere ($pkg_ver)."
