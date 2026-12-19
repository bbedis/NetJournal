# Market Admin App — Setup Status

**Date:** 2026-12-17  
**Status:** Scaffolded, structure ready, npm install pending

## ✅ Completed

1. **Angular 21 app scaffolded** — `src/frontend/netjournal-market-admin/`
2. **Directory structure created:**
   - `src/app/core/` — services (MarketApiService)
   - `src/app/shared/` — shared components (placeholder)
   - `src/app/features/` — feature modules (dashboard, providers, instruments, quotes, runs, articles)
3. **Configuration files:**
   - `vitest.config.ts` — copied from netjournal-app with aliases
   - `src/environments/environment.ts` — dev config (apiBaseUrl: http://localhost:5001)
   - `src/environments/environment.prod.ts` — prod config
4. **Core service created:**
   - `MarketApiService` — full API client with all endpoints (providers, instruments, quotes, runs, articles)
5. **Routing set up:**
   - `app.routes.ts` — lazy-loaded routes for all features
6. **Dashboard component created:**
   - Basic stats display (providers, instruments, quotes, runs counts)

## ⚠️ Pending

### npm install issue
**Error:** `Cannot read properties of null (reading 'edgesOut')`  
**Cause:** Known npm bug with certain package versions  
**Solution options:**
1. Use `npm install --legacy-peer-deps` (recommended)
2. Use `yarn install` instead
3. Delete `package-lock.json` and retry
4. Use `npm cache clean --force` then retry

### Next steps after npm install works:

1. **Install Angular Material:**
   ```bash
   ng add @angular/material
   ```

2. **Create feature components:**
   - `providers.component.ts` — list providers, edit quotas
   - `instruments.component.ts` — filter by kind/continent/country, toggle enabled
   - `quotes.component.ts` — table + charts per instrument
   - `runs.component.ts` — collection runs history
   - `articles.component.ts` — review workflow (draft → publish/reject) with FR/EN tabs

3. **Add error interceptor** (copy pattern from netjournal-app)

4. **Write Vitest specs** for each component/service (T6.3)

5. **Test locally:**
   ```bash
   npm start
   # Should open on http://localhost:4200 (or next available port)
   ```

## 📋 Design Notes

Per design-taste-frontend skill:
- **Style:** Clean, professional, not AI-generated looking
- **Framework:** Angular 21 + Material Design
- **Principles:**
  - Equal left/right content edges
  - One section per screen
  - Hover micro-animations (cards lift 2px, buttons step on hover)
  - Real icons (not drawn)
  - No caption/description under images
  - Professional color palette (not violet/lavender)

## 🔗 API Endpoints (Market API on :5001)

- `GET /api/market/providers` — list providers
- `PUT /api/market/providers/{id}` — update provider
- `GET /api/market/instruments` — list instruments
- `PUT /api/market/instruments/{id}` — update instrument
- `GET /api/market/quotes?instrumentId&from&to` — list quotes
- `GET /api/market/runs` — list collection runs
- `GET /api/market/articles?status` — list articles
- `POST /api/market/articles/{id}/publish` — publish article
- `POST /api/market/articles/{id}/reject` — reject article

## 📝 Notes

- Market dev stack running on :5001 (API) and :5433 (Postgres)
- Market collect scheduled every 20 minutes
- LM Studio spike (T5.4) attempted but 0 candidates (need 2+ days of data for % change calculation)
- Design skill loaded but npm install blocked — structure ready for when install works