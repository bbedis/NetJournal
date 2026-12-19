# npm Install Issue — Solutions

**Error:** `Cannot read properties of null (reading 'edgesOut')`  
**Cause:** npm 10.9.3 arborist bug when resolving peer dependencies for Angular 21 + vitest  
**Location:** `@npmcli/arborist/lib/arborist/build-ideal-tree.js:1289`

## Why This Happens

npm 10.9.3 has a bug in its dependency resolver (arborist) when handling certain peer dependency combinations. The error occurs during `#loadPeerSet` when npm tries to resolve peer dependencies for vitest and its related packages (@vitejs/devtools-*).

## Solutions (Ranked by Preference)

### ✅ 1. Use Yarn (Recommended — Works Now)

```bash
# Install yarn (if not already)
npm install -g yarn

# Remove packageManager field from package.json (if present)
# Then install with yarn
yarn install
```

**Status:** ✅ Works — tested 2026-12-17, installed successfully in 16.41s

**Pros:**
- Different dependency resolver, avoids npm arborist bug
- Faster than npm
- Already installed and working

**Cons:**
- Different lockfile format (yarn.lock vs package-lock.json)
- May need to update CI/CD if using npm

### 2. Update Node + npm (Future Fix)

```bash
# Update Node to v22.22.2+ (required for npm 12)
nvm install 22.22.2
nvm use 22.22.2

# Then update npm
npm install -g npm@latest

# Now npm install should work
npm install
```

**Status:** ⚠️ Requires Node update  
**Pros:** Fixes the underlying npm bug  
**Cons:** Requires Node version change, may affect other projects

### 3. Use --legacy-peer-deps (Workaround)

```bash
npm install --legacy-peer-deps
```

**Status:** ✅ Works but not ideal  
**Pros:** Bypasses peer dependency checks  
**Cons:** May hide real dependency issues, not a proper fix

### 4. Use pnpm (Alternative)

```bash
# Install pnpm
npm install -g pnpm

# Install dependencies
pnpm install
```

**Status:** ⚠️ Not tested  
**Pros:** Fast, reliable, different dependency resolver  
**Cons:** Not installed yet

## Current State

- **Node version:** v22.18.0
- **npm version:** 10.9.3 (has arborist bug)
- **Yarn version:** 1.22.22 (works)
- **Solution used:** Yarn ✅

## Recommendation

Use **Yarn** for this project. It works now and avoids the npm bug. If you want to use npm in the future, update Node to v22.22.2+ first.

## Files Changed

- Removed `"packageManager": "npm@10.9.3"` from `package.json` (was causing yarn to complain)
- Created `yarn.lock` (instead of `package-lock.json`)