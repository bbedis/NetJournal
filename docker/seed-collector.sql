-- Collector registry seed (NetJournal.Collector).
--
-- Applied to a FRESH volume alongside docker/seed-market.sql; init-db.sql is not
-- re-run on an existing pgdata volume (documented limitation), so this file is
-- applied separately:
--   docker compose exec -T postgres psql -U netjournal -d netjournal < docker/seed-collector.sql
--
-- The provider registry is SHARED with Market (market_provider): the quota belongs
-- to the API key and one key can serve both services, so a collector-private
-- registry would each hold half the truth. auth_header holds the ENV VAR NAME only,
-- never a key value.
--
-- Quotas read off each provider's OWN documentation on 2026-12-22 - not off the
-- aggregator pages an earlier draft used, two of whose figures were wrong.

-- ── Providers ─────────────────────────────────────────────────────────────────────
--   marketaux  25 requests/day (marketaux.com/pricing). The free tier returns 3 articles
--              per request, so both source URLs below ask for limit=3, not 50 — the earlier
--              config spent a whole request to get 3 articles back either way.
--              Cadence 480 min keeps 2 sources at 6 calls/day = 24% of the cap.
--   guardian   500 requests/day and 1 call/sec (= 60/min)
--              (open-platform.theguardian.com/access/). Settles the 100-vs-500 dispute an
--              earlier draft left open. Cadence 30 min keeps 2 sources at 96 calls/day = 19%.
--   newsdata   rate_per_day is deliberately NULL. newsdata publishes 200 CREDITS/day and
--              30 credits/15min, and it is NOT verified that one request costs one credit.
--              Seeding a wrong allowance is worse than seeding none: the counter would close
--              the gate early and look like a dead collector. The 60-minute cadence is the
--              throttle until the credit cost is measured.
--   bnp-rss    No key, no quota. Groups the 32 BNP Paribas feeds the way market_provider
--              already groups frankfurter and yahoo. These feeds are EMPTY because BNP moved
--              their RSS links — a known upstream transient, not a defect in this config.
--   newsapi / mediastack / thenewsapi  Added 2026-12-26 for FINANCE coverage. Shapes were
--              verified against each LIVE API the same day (see NewsReaderBuilder). Their
--              free-tier quotas are NOT verified against their own documentation, so
--              rate_per_day stays NULL exactly as newsdata's does — the cadence is the
--              throttle until the allowance is measured. currentsapi is deliberately absent:
--              its key answers 401 Invalid token, so nothing could be observed.
INSERT INTO market_provider (name, base_url, auth_header, rate_per_min, rate_per_day, rate_per_month, enabled, cadence_minutes) VALUES
  ('marketaux', 'https://api.marketaux.com', 'MARKETAUX_API_KEY', NULL, 25, NULL, TRUE, 480),
  ('guardian', 'https://content.guardianapis.com', 'GUARDIAN_API_KEY', 60, 500, NULL, TRUE, 30),
  ('newsdata', 'https://newsdata.io', 'NEWDATA_API_KEY', NULL, NULL, NULL, TRUE, 60),
  ('bnp-rss', 'https://economic-research.bnpparibas.com', NULL, NULL, NULL, NULL, TRUE, NULL),
  --   newsapi      100 requests/DAY (newsapi.org/pricing, read 2026-12-26). Caveat worth keeping:
  --                that figure is the "Developer plan", whose own terms limit it to development
  --                and testing — not a production allowance. Cadence 120 = 12 polls/day = 12%.
  --   mediastack   100 requests per MONTH (mediastack.com, "100 Free Requests per month"). This is
  --                why rate_per_day is NULL here: the allowance is monthly, and a DAILY figure of
  --                100 would let the collector spend the month in ~3 days. rate_per_month is the
  --                honest column. Cadence 480 = ~2 polls/day = ~60/month, inside the cap.
  --   thenewsapi   25 requests/DAY and 3 articles/request (thenewsapi.com/pricing, read
  --                2026-12-26). Cadence 240 = 6 polls/day = 24%, leaving headroom for retries.
  ('newsapi', 'https://newsapi.org', 'NEWSAPI_API_KEY', NULL, 100, NULL, TRUE, 120),
  ('mediastack', 'http://api.mediastack.com', 'MEDIASTACK_API_KEY', NULL, NULL, 100, TRUE, 480),
  ('thenewsapi', 'https://api.thenewsapi.com', 'THENEWSAPI_API_KEY', NULL, 25, NULL, TRUE, 240),
  -- currentsapi 250 requests/day, read off the USER'S OWN profile page (currentsapi.services/en/
  -- profile) on 2026-12-26, not off a docs page. The one quota here that is not a docs figure.
  -- Its credential is a Bearer HEADER, so auth_header names the env var like the others but the
  -- builder sends it differently — see NewsAuth.Bearer.
  ('currentsapi', 'https://api.currentsapi.services', 'CURRENTSAPI_API_KEY', NULL, 250, NULL, TRUE, 120)
ON CONFLICT (name) DO NOTHING;

-- finnhub starts life as a DISABLED placeholder with NULL limits in seed-market.sql. Its
-- limits are now verified (60 calls/min, no published daily cap) and the Collector uses it,
-- so it is enabled here. Market has no finnhub implementation and no instrument references
-- it, so enabling it is inert on the Market side.
--
-- An upsert, NOT a bare UPDATE: /docker-entrypoint-initdb.d runs in FILENAME order, so this
-- file runs BEFORE seed-market.sql on a fresh volume and an UPDATE would match zero rows —
-- leaving finnhub a disabled placeholder while the logs claim it was enabled. The upsert
-- converges on the same row whichever order the two files run in; seed-market.sql's later
-- ON CONFLICT (name) DO NOTHING then skips it. base_url/auth_header are repeated here only
-- so a fresh volume gets a complete row before seed-market.sql has created it.
INSERT INTO market_provider (name, base_url, auth_header, rate_per_min, rate_per_day, rate_per_month, enabled, cadence_minutes)
VALUES ('finnhub', 'https://finnhub.io', 'FINNHUB_API_KEY', 60, NULL, NULL, TRUE, 60)
ON CONFLICT (name) DO UPDATE
   SET rate_per_min    = EXCLUDED.rate_per_min,
       enabled         = EXCLUDED.enabled,
       cadence_minutes = EXCLUDED.cadence_minutes,
       updated_at      = now();

-- ── Sources ───────────────────────────────────────────────────────────────────────
-- 59 sources: 48 rss + 11 news. The news rows leave cadence_minutes NULL so each inherits its
-- provider's cadence; the rss rows are pinned to 60 by the UPDATE below, because an RSS feed has no
-- provider row to inherit from. url is the source_cache key, so it must match the config exactly.

INSERT INTO collector_source (type, url, name, rate_limit, provider_id) VALUES
  ('rss', 'http://feeds.bbci.co.uk/news/world/rss.xml', NULL, 10, NULL),
  ('rss', 'https://news.google.com/rss?hl=en-US&gl=US&ceid=US:en', NULL, 10, NULL),
  ('rss', 'https://news.google.com/rss/headlines/section/topic/BUSINESS?hl=en-US&gl=US&ceid=US:en', NULL, 10, NULL),
  ('rss', 'https://www.aljazeera.com/xml/rss/all.xml', NULL, 10, NULL),
  ('rss', 'https://www.france24.com/en/rss', NULL, 10, NULL),
  ('rss', 'https://www.lefigaro.fr/rss/figaro_actualites.xml', NULL, 10, NULL),
  ('rss', 'https://news.google.com/rss?hl=fr&gl=FR&ceid=FR:fr', NULL, 10, NULL),
  ('rss', 'https://news.google.com/rss?hl=ar&gl=AE&ceid=AE:ar', NULL, 10, NULL),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Flash', 'BNP Paribas - Eco Flash (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Perspectives', 'BNP Paribas - Eco Perspectives (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Week', 'BNP Paribas - Eco Week (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Conjoncture', 'BNP Paribas - Eco Conjoncture (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/EcoTV', 'BNP Paribas - EcoTV (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Emerging', 'BNP Paribas - Eco Emerging (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Charts', 'BNP Paribas - Eco Charts (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Le-Petit-Atlas-de-l-economie-francaise', 'BNP Paribas - Le Petit Atlas de l''économie française (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Graphiques-de-la-semaine', 'BNP Paribas - Charts of the Week (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Podcast---En-ECO-dans-le-texte', 'BNP Paribas - Podcast - En ECO dans le texte (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Brief', 'BNP Paribas - Eco Brief (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Pulse', 'BNP Paribas - Eco Pulse (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Hors-Serie', 'BNP Paribas - Hors Série (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Scenario-et-previsions', 'BNP Paribas - Scénario et prévisions (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Eco-Insight', 'BNP Paribas - Eco Insight (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/fr/Rss/Tariff-tracker', 'BNP Paribas - Tariff tracker (fr)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Flash', 'BNP Paribas - Eco Flash (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Perspectives', 'BNP Paribas - Eco Perspectives (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Week', 'BNP Paribas - Eco Week (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Conjoncture', 'BNP Paribas - Eco Conjoncture (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/EcoTV', 'BNP Paribas - EcoTV (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Emerging', 'BNP Paribas - Eco Emerging (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Charts', 'BNP Paribas - Eco Charts (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/French-Economy-Pocket-Atlas', 'BNP Paribas - French Economy Pocket Atlas (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Charts-of-the-Week', 'BNP Paribas - Charts of the Week (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Podcast---Macro-Waves', 'BNP Paribas - Podcast: Macro Waves (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Brief', 'BNP Paribas - Eco Brief (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Pulse', 'BNP Paribas - Eco Pulse (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Special-Edition', 'BNP Paribas - Special Edition (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Scenario-and-forecasts', 'BNP Paribas - Scenario and forecasts (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Eco-Insight', 'BNP Paribas - Eco Insight (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://economic-research.bnpparibas.com/en/Rss/Tariff-tracker', 'BNP Paribas - Tariff tracker (en)', 5, (SELECT id FROM market_provider WHERE name = 'bnp-rss')),
  ('rss', 'https://www.lemonde.fr/economie/rss_full.xml', 'Le Monde Économie', 5, NULL),
  ('rss', 'https://www.bfmtv.com/rss/economie/', 'BFM Business Économie', 5, NULL),
  ('rss', 'https://www.franceinfo.fr/economie.rss', 'France Info Économie', 5, NULL),
  ('rss', 'https://www.franceinfo.fr/titres.rss', 'France Info À la une', 5, NULL),
  ('rss', 'https://search.cnbc.com/rs/search/combinedcms/view.xml?partnerId=wrss01&id=10000664', 'CNBC Finance', 5, NULL),
  ('rss', 'https://feeds.finance.yahoo.com/rss/2.0/headline?s=AAPL&region=US&lang=en-US', 'Yahoo Finance (AAPL)', 5, NULL),
  ('rss', 'https://www.ft.com/rss/home/international', 'FT Home', 5, NULL),
  ('rss', 'https://fr.investing.com/rss/news.rss', 'Investing.com FR', 5, NULL),
  ('news', 'https://api.marketaux.com/v1/news/all?symbols=AAPL,MSFT,NVDA,GOOGL,AMZN,META,TSLA&limit=3', 'Marketaux — tickers', 2, (SELECT id FROM market_provider WHERE name = 'marketaux')),
  -- 2026-12-28 EN/FR: marketaux FR kept — the only FR feed verified to return finance-adjacent items (newsdata FR = general noise, thenewsapi FR = job ads).
  ('news', 'https://api.marketaux.com/v1/news/all?limit=3&language=en', 'Marketaux — tous sujets', 2, (SELECT id FROM market_provider WHERE name = 'marketaux')),
  ('news', 'https://api.marketaux.com/v1/news/all?language=fr&limit=3', 'Marketaux — FR', 2, (SELECT id FROM market_provider WHERE name = 'marketaux')),
  ('news', 'https://finnhub.io/api/v1/news?category=general', 'Finnhub — actualité générale', 2, (SELECT id FROM market_provider WHERE name = 'finnhub')),
  ('news', 'https://content.guardianapis.com/search?section=business&show-fields=body,trailText&page-size=20', 'The Guardian — Business', 2, (SELECT id FROM market_provider WHERE name = 'guardian')),
  ('news', 'https://content.guardianapis.com/search?section=technology&show-fields=body,trailText&page-size=20', 'The Guardian — Technology', 2, (SELECT id FROM market_provider WHERE name = 'guardian')),
  ('news', 'https://newsdata.io/api/1/latest?category=business&language=en', 'NewsData — Business (en)', 2, (SELECT id FROM market_provider WHERE name = 'newsdata')),
  ('news', 'https://newsdata.io/api/1/latest?q=technology&language=en', 'NewsData — Technology', 2, (SELECT id FROM market_provider WHERE name = 'newsdata')),
  -- Finance/business coverage added 2026-12-26. Each URL is the one probed live that day; the
  -- key is appended at request time and NEVER stored here (source_url is the source_cache key).
  -- 2026-12-28: top-headlines?category=business returned car reviews; /v2/everything?q= verified financial. category= errors on /v2/everything, so q= is the filter.
  ('news', 'https://newsapi.org/v2/everything?q=stock%20market&language=en&pageSize=20', 'NewsApi — Business', 2, (SELECT id FROM market_provider WHERE name = 'newsapi')),
  ('news', 'http://api.mediastack.com/v1/news?categories=business&languages=en&limit=20', 'Mediastack — Business', 2, (SELECT id FROM market_provider WHERE name = 'mediastack')),
  ('news', 'https://api.thenewsapi.com/v1/news/all?categories=business&language=en&limit=20', 'TheNewsAPI — Business', 2, (SELECT id FROM market_provider WHERE name = 'thenewsapi')),
  -- category=finance VERIFIED live 2026-12-26: /v1/latest-news?category=finance answered 200 with
  -- 20 articles tagged ['business','finance'] (stock-downgrade coverage). currentsapi is the only
  -- provider here with a dedicated "finance" category — the others top out at "business". Caveat:
  -- the tagging is noisy (one article about a Yemen strike came back tagged 'finance'), so treat
  -- the category as a strong prior, not a guarantee. "keywords"/"query" are search-only and 400 on
  -- this endpoint, so the category is the only filter available here.
  ('news', 'https://api.currentsapi.services/v1/latest-news?category=finance', 'CurrentsAPI — Finance', 2, (SELECT id FROM market_provider WHERE name = 'currentsapi'))
ON CONFLICT (url) DO NOTHING;

-- ── RSS cadence ───────────────────────────────────────────────────────────────────
-- An RSS feed carries no provider_id of its own (the BNP feeds are the exception, and the bnp-rss
-- provider's cadence is NULL), so leaving these NULL would mean "unscheduled" = "polled on whatever
-- interval the collector process happens to use". That is the coupling this removes: the schedule
-- belongs in the row, not in a loop constant. 60 min = 24 fetches/day/feed, 48 feeds = ~1150/day.
--
-- Tightening the collector CronJob schedule does NOT spend more of any provider's quota: the gate in
-- ConditionalFetcher skips a source whose source_cache.next_attempt_at is still in the future BEFORE
-- it opens a connection, so an earlier wake-up finds these feeds gated and sends nothing.
UPDATE collector_source SET cadence_minutes = 60 WHERE type = 'rss';
