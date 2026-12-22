import { test, expect } from '@playwright/test';
import { Client } from 'pg';

// ─────────────────────────────────────────────────────────────────────────────
// Per-feed collector DB gate — the "real collector sources" proof for the full sim.
//
// Where full-flow.spec.ts gates on the Search API surfacing the text query "Business"
// (a single feed), this gate proves the COLLECTOR fetched + persisted EACH of the 8 real
// economy/finance feeds (the T4.2 set wired into the collector service) by asserting one
// `articles` row per source_name straight from Postgres — the very table the collector
// writes to. It is the per-feed counterpart of the pipeline-wide "Business" gate.
//
// Live-strict (user-chosen "live internet OK"): it exercises real feeds over the internet,
// so a dead/blocked feed fails the gate rather than hollow-passing. 304/cooldown cannot be
// forced on live feeds, so they are NOT asserted here (they are covered deterministically by
// ConditionalFetcherTests / RateLimiterFactoryTests / CollectArticlesHandlerTests); this gate
// proves the fetch -> persist path runs per feed.
//
// source_name is SourceConfig.Name (see RssReaderBuilder.Build), so the asserted names MUST
// match the seeded `name` values in docker/seed-collector-e2e.sql exactly — keep them in sync
// when a feed is added/removed. (They used to be Collector__Sources__1..8__Name in
// docker-compose.e2e.full.yml; the list moved into the database, so the env vars are gone.)
//
// Env: PG_URL points at the collector's Postgres (set by docker-compose.e2e.full.yml).
// ─────────────────────────────────────────────────────────────────────────────

const PG_URL =
  process.env.PG_URL || 'postgres://postgres:postgres@localhost:5432/netjournal';

// The 8 real feeds the collector service collects (sources 1..8). The source 0 Google
// Business feed feeds the full-flow "Business" gate and is asserted there, not here.
const REAL_FEED_SOURCES = [
  'Le Monde Économie',
  'BFM Business Économie',
  'France Info Économie',
  'France Info À la une',
  'CNBC Finance',
  'Yahoo Finance (AAPL)',
  'FT Home',
  'Investing.com FR',
];

// The LLM pipeline is serial + slow; give the gate a long budget (default 30 min).
const GATE_TIMEOUT_MS = Number(process.env.COLLECTOR_E2E_GATE_TIMEOUT_MS || 30 * 60_000);
const POLL_MS = 5_000;

test.describe('NetJournal E2E — collector real-feeds DB gate', () => {
  test.setTimeout(GATE_TIMEOUT_MS + 60_000);

  test('collector persisted >=1 article for each of the 8 real feeds', async () => {
    const deadline = Date.now() + GATE_TIMEOUT_MS;
    let last = '';
    let client: Client | null = null;

    try {
      while (Date.now() < deadline) {
        try {
          // A NEW Client each cycle: node-pg clients are single-use — after a failed
          // connect() the same instance throws "Client has already been connected" on
          // every retry, which would mask the real error (DNS, auth, …) for the whole
          // gate budget. Postgres may not be up when this starts, and a transient drop
          // mid-poll must not abort the gate.
          if (!client) {
            client = new Client({ connectionString: PG_URL });
            await client.connect();
          }
          const { rows } = await client.query<{ source_name: string }>(
            'SELECT DISTINCT source_name FROM articles WHERE source_name IS NOT NULL',
          );
          const present = new Set(rows.map((r) => r.source_name));
          const missing = REAL_FEED_SOURCES.filter((s) => !present.has(s));

          if (missing.length === 0) return; // all 8 feeds persisted — gate satisfied
          last = `present=${present.size}/${REAL_FEED_SOURCES.length} missing=[${missing.join(', ')}]`;
        } catch (e) {
          last = `connect/query error: ${String(e)}`;
          try {
            await client?.end();
          } catch {
            /* already closed */
          }
          client = null;
        }
        await new Promise((r) => setTimeout(r, POLL_MS));
      }

      throw new Error(`per-feed gate timed out after ${GATE_TIMEOUT_MS}ms. last state: ${last}`);
    } finally {
      if (client) {
        try {
          await client.end();
        } catch {
          /* ignore */
        }
      }
    }
  });
});
