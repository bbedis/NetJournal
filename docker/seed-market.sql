-- Market intelligence seed (NetJournal.Market).
--
-- Applied to a FRESH volume: init-db.sql is not re-run on an existing pgdata volume
-- (documented limitation), so this file is applied separately:
--   docker compose exec -T postgres psql -U netjournal -d netjournal < docker/seed-market.sql
-- market_instrument is keyed UNIQUE (provider_id, symbol), so re-running this file after an
-- instrument changes provider leaves the old row behind. Recreate the volume to reset.
--
-- Providers: quotas verified from each provider's own pricing page on 2026-12-16 and, where a
-- key exists, confirmed by a live call — not only by the docs. auth_header holds the ENV VAR
-- NAME only, never a key value (spec §7.2).
--
--   frankfurter  no key, no quota. ECB reference FX rates. XAU/XAG come back as OUNCES PER USD,
--                so the price is 1/rate — FrankfurterDataProvider inverts them.
--   eodhd        20 calls/day, 20/min, 1 year of history; new accounts also get a one-time
--                500-call welcome bonus (whether it lifts the daily cap is not stated).
--                404s are billed. Indices are spelled SYMBOL.INDX (GSPC.INDX).
--   tiingo       1000/day, 50/hour, 500 unique symbols/month. Free coverage is US & Chinese
--                equities plus ETFs — non-US listings 404 (confirmed live).
--   yahoo        UNOFFICIAL. No published quota, no SLA, and its terms restrict commercial use.
--                The only source verified against all 27 instruments. Occasionally 429s with no
--                server-supplied delay, which is why nothing depends on it alone.
--   fmp          250 credits/day. /api/v3/quote is retired ("Legacy endpoints being no longer
--                supported"); /stable/quote is the live one. Free tier covers indices and US
--                equities; commodities and non-US equities are premium.
--   marketstack  100 requests/month, EOD only, non-commercial. Kept as a monthly reference and
--                deliberately placed in NO daily chain — 100/month cannot carry a daily run.
--   twelvedata   8/min, 800/day. Free tier is US equities, ETFs, forex and crypto; the pricing
--                page lists no indices and no commodity market data. Enabled, unplaced.
--   stooq        Cannot be used: it answers with a JavaScript proof-of-work challenge
--                ("This site requires JavaScript to verify your browser"). Kept, disabled.
--   polygon      Polygon.io — renamed Massive on 2025-10-30; api.polygon.io still answers.
--                Free "Stocks Basic": 5 calls/min, no published daily cap, 2 years of US EOD
--                history, one call per date range. Verified live 2026-12-25 (HTTP 200, the
--                {results[]} bar shape confirmed) — the backfill's cheapest US path.
--
-- VERIFIED 2026-12-17 (T8.5) — live calls, closing prices for 2026-12-17:
--   * EODHD indices IXIC / DJI / FCHI / GDAXI / N225 / HSI .INDX: data returned. GSPC.INDX
--     was verified earlier (T8.4). FTSE.INDX: symbol accepted but ZERO rows on every period
--     tried (free tier); the search endpoint indexes no .INDX codes, so the correct spelling
--     is unknown. EODHD dropped from the ^FTSE chain (Yahoo 8/8 verified in T8.4, FMP second).
--   * EODHD non-US equities TTE.PA, SAP.XETRA, HSBA.LSE, RR.LSE: data returned (MC.PA earlier).
-- UNVERIFIED:
--   * FMP ^FCHI and ^GDAXI returned an empty body rather than a price or an error, so it is
--     unknown whether FMP covers them or was throttling. They have no FMP fallback.

INSERT INTO market_provider (name, base_url, auth_header, rate_per_min, rate_per_day, rate_per_month, enabled) VALUES
  ('frankfurter',  'https://api.frankfurter.dev/v2',        NULL,                    NULL, NULL, NULL, TRUE),
  ('eodhd',        'https://eodhd.com/api/eod',             'EODHD_API_KEY',         20,   20,   NULL, TRUE),
  ('twelvedata',   'https://api.twelvedata.com',            'TWELVEDATA_API_KEY',    8,    800,  NULL, TRUE),
  ('alphavantage', 'https://www.alphavantage.co',           'ALPHAVANTAGE_API_KEY',  NULL, 25,   NULL, TRUE),
  ('tiingo',       'https://api.tiingo.com',                'TIINGO_API_KEY',        NULL, 1000, 500,  TRUE),
  ('marketstack',  'https://api.marketstack.com',           'MARKETSTACK_API_KEY',   NULL, NULL, 100,  TRUE),
  ('yahoo',        'https://query1.finance.yahoo.com',     NULL,                    NULL, NULL, NULL, TRUE),
  ('fmp',          'https://financialmodelingprep.com',    'FMP_API_KEY',            NULL, 250,  NULL, TRUE),
  ('polygon',      'https://api.polygon.io',               'POLYGON_API_KEY',        5,    NULL, NULL, TRUE),
  -- alpaca's limit was read off the LIVE response headers on 2026-12-26 (X-Ratelimit-Limit: 200),
  -- so rate_per_min is measured, not guessed. rate_per_day stays NULL on purpose: Alpaca publishes
  -- no daily cap I could verify, and inventing one would be a made-up quota — the per-minute pacer
  -- is the only bound. auth_header names the KEY-ID env var; the SECRET rides as a second header
  -- resolved separately by the factory (ALPACA_API_SECRET), so one name fits this column.
  ('alpaca',       'https://data.alpaca.markets',          'ALPACA_API_KEY_ID',      200,  NULL, NULL, TRUE)
ON CONFLICT (name) DO NOTHING;

-- Existing volumes already hold the disabled placeholder row, and ON CONFLICT DO NOTHING
-- would leave it disabled — re-assert the verified limits here.
UPDATE market_provider
   SET enabled = TRUE, rate_per_min = 5, rate_per_day = NULL, rate_per_month = NULL
 WHERE name = 'polygon';

-- Same trap for alpaca, which was seeded disabled on 2026-12-25 before its limit was measured.
UPDATE market_provider
   SET enabled = TRUE, rate_per_min = 200, rate_per_day = NULL, rate_per_month = NULL
 WHERE name = 'alpaca';

-- Placeholders: no wrapper code yet, disabled until their limits are verified (spec §1.2.5).
-- (polygon moved to the verified block above on 2026-12-25; alpaca on 2026-12-26.)
INSERT INTO market_provider (name, base_url, auth_header, rate_per_min, rate_per_day, rate_per_month, enabled) VALUES
  ('finnhub', 'https://finnhub.io',        'FINNHUB_API_KEY',  NULL, NULL, NULL, FALSE),
  ('stooq',   'https://stooq.com',         NULL,               NULL, NULL, NULL, FALSE)
ON CONFLICT (name) DO NOTHING;

-- The curated universe (spec §3). provider_id is the position-0 entry of the chain below.
WITH p(name) AS (
  SELECT 'frankfurter' UNION ALL SELECT 'eodhd' UNION ALL SELECT 'tiingo' UNION ALL SELECT 'yahoo'
), prov AS (
  SELECT mp.id, mp.name FROM market_provider mp JOIN p USING (name)
)
INSERT INTO market_instrument (symbol, name, kind, continent, country, currency, provider_id, fetch_frequency, enabled) VALUES
  -- Metals (Frankfurter — the only source; EODHD dropped precious metals entirely)
  ('XAU', 'Gold',          'commodity', 'Global',  NULL, 'USD', (SELECT id FROM prov WHERE name='frankfurter'), 'daily', TRUE),
  ('XAG', 'Silver',        'commodity', 'Global',  NULL, 'USD', (SELECT id FROM prov WHERE name='frankfurter'), 'daily', TRUE),
  -- Global indices (EODHD — 8 of the 20 daily calls)
  ('^GSPC', 'S&P 500',             'index', 'North America', NULL, 'USD', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  ('^IXIC', 'NASDAQ Composite',    'index', 'North America', NULL, 'USD', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  ('^DJI',  'Dow Jones Industrial','index', 'North America', NULL, 'USD', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  ('^FCHI', 'CAC 40',              'index', 'Europe',        NULL, 'EUR', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  ('^GDAXI','DAX',                 'index', 'Europe',        NULL, 'EUR', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  ('^FTSE', 'FTSE 100',            'index', 'Europe',        NULL, 'GBP', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  ('^N225', 'Nikkei 225',          'index', 'Asia',          NULL, 'JPY', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  ('^HSI',  'Hang Seng',           'index', 'Asia',          NULL, 'HKD', (SELECT id FROM prov WHERE name='eodhd'), 'daily', TRUE),
  -- Crude (Yahoo — EODHD's commodities endpoint costs 5 calls per request and was moved off)
  ('BZ.F', 'Brent Crude', 'commodity', 'Global', NULL, 'USD', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('CL.F', 'WTI Crude',   'commodity', 'Global', NULL, 'USD', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  -- US equities (Tiingo — largest verified equity budget)
  ('AAPL', 'Apple Inc.',         'stock', 'North America', 'US', 'USD', (SELECT id FROM prov WHERE name='tiingo'), 'daily', TRUE),
  ('MSFT', 'Microsoft Corp.',    'stock', 'North America', 'US', 'USD', (SELECT id FROM prov WHERE name='tiingo'), 'daily', TRUE),
  ('GOOGL','Alphabet Inc.',      'stock', 'North America', 'US', 'USD', (SELECT id FROM prov WHERE name='tiingo'), 'daily', TRUE),
  ('NVDA', 'NVIDIA Corp.',       'stock', 'North America', 'US', 'USD', (SELECT id FROM prov WHERE name='tiingo'), 'daily', TRUE),
  ('AMZN', 'Amazon.com Inc.',    'stock', 'North America', 'US', 'USD', (SELECT id FROM prov WHERE name='tiingo'), 'daily', TRUE),
  ('META', 'Meta Platforms Inc.','stock', 'North America', 'US', 'USD', (SELECT id FROM prov WHERE name='tiingo'), 'daily', TRUE),
  -- Non-US equities (Yahoo — the only source verified against all of them)
  ('MC.PA',   'LVMH',                 'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('TTE.PA',  'TotalEnergies',        'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('SAP.DE',  'SAP SE',               'stock', 'Europe', 'DE', 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('ASML.AS', 'ASML Holding',         'stock', 'Europe', 'NL', 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('NESN.SW', 'Nestlé',               'stock', 'Europe', 'CH', 'CHF', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('NOVN.SW', 'Novartis',             'stock', 'Europe', 'CH', 'CHF', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('HSBA.L',  'HSBC Holdings',        'stock', 'Europe', 'UK', 'GBP', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('RR.L',    'Rolls-Royce Holdings', 'stock', 'Europe', 'UK', 'GBP', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('7203.T',  'Toyota Motor Corp.',   'stock', 'Asia',   'JP', 'JPY', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE)
ON CONFLICT (provider_id, symbol) DO NOTHING;

-- Ordered fetch chain. Position 0 is the provider named above; later positions are tried in
-- order when the previous one fails, is rate-limited, or has no quota left. provider_symbol is
-- per row because the same instrument is not spelled the same way everywhere.
WITH chain(instrument_symbol, provider_name, provider_symbol, position) AS (
  VALUES
    -- Metals: Frankfurter first, Yahoo futures as the fallback
    ('XAU', 'frankfurter', 'XAU',    0), ('XAU', 'yahoo', 'GC=F', 1),
    ('XAG', 'frankfurter', 'XAG',    0), ('XAG', 'yahoo', 'SI=F', 1),
    -- Indices: EODHD .INDX first (7 daily calls; FTSE.INDX returns no data, see header),
    -- then Yahoo, then FMP where verified
    ('^GSPC', 'eodhd', 'GSPC.INDX',  0), ('^GSPC', 'yahoo', '^GSPC', 1), ('^GSPC', 'fmp', '^GSPC', 2),
    ('^IXIC', 'eodhd', 'IXIC.INDX',  0), ('^IXIC', 'yahoo', '^IXIC', 1), ('^IXIC', 'fmp', '^IXIC', 2),
    ('^DJI',  'eodhd', 'DJI.INDX',   0), ('^DJI',  'yahoo', '^DJI',  1), ('^DJI',  'fmp', '^DJI',  2),
    ('^FCHI', 'eodhd', 'FCHI.INDX',  0), ('^FCHI', 'yahoo', '^FCHI', 1),
    ('^GDAXI','eodhd', 'GDAXI.INDX', 0), ('^GDAXI','yahoo', '^GDAXI',1),
    ('^FTSE', 'yahoo', '^FTSE', 0), ('^FTSE', 'fmp', '^FTSE', 1),
    ('^N225', 'eodhd', 'N225.INDX',  0), ('^N225', 'yahoo', '^N225', 1), ('^N225', 'fmp', '^N225', 2),
    ('^HSI',  'eodhd', 'HSI.INDX',   0), ('^HSI',  'yahoo', '^HSI',  1), ('^HSI',  'fmp', '^HSI',  2),
    -- Crude: Yahoo only. No verified free fallback — EODHD's commodities endpoint is a
    -- different endpoint at 5 calls per request and was deliberately moved off EODHD.
    ('BZ.F', 'yahoo', 'BZ=F', 0),
    ('CL.F', 'yahoo', 'CL=F', 0),
    -- US equities: Tiingo first, then Yahoo, then FMP
    ('AAPL', 'tiingo', 'AAPL', 0), ('AAPL', 'yahoo', 'AAPL', 1), ('AAPL', 'fmp', 'AAPL', 2),
    ('MSFT', 'tiingo', 'MSFT', 0), ('MSFT', 'yahoo', 'MSFT', 1), ('MSFT', 'fmp', 'MSFT', 2),
    ('GOOGL','tiingo', 'GOOGL',0), ('GOOGL','yahoo', 'GOOGL',1), ('GOOGL','fmp', 'GOOGL',2),
    ('NVDA', 'tiingo', 'NVDA', 0), ('NVDA', 'yahoo', 'NVDA', 1), ('NVDA', 'fmp', 'NVDA', 2),
    ('AMZN', 'tiingo', 'AMZN', 0), ('AMZN', 'yahoo', 'AMZN', 1), ('AMZN', 'fmp', 'AMZN', 2),
    ('META', 'tiingo', 'META', 0), ('META', 'yahoo', 'META', 1), ('META', 'fmp', 'META', 2),
    -- Non-US equities: Yahoo first. EODHD second only where its exchange code is documented.
    ('MC.PA',   'yahoo', 'MC.PA',   0), ('MC.PA',   'eodhd', 'MC.PA',    1),
    ('TTE.PA',  'yahoo', 'TTE.PA',  0), ('TTE.PA',  'eodhd', 'TTE.PA',   1),
    ('SAP.DE',  'yahoo', 'SAP.DE',  0), ('SAP.DE',  'eodhd', 'SAP.XETRA',1),
    ('HSBA.L',  'yahoo', 'HSBA.L',  0), ('HSBA.L',  'eodhd', 'HSBA.LSE', 1),
    ('RR.L',    'yahoo', 'RR.L',    0), ('RR.L',    'eodhd', 'RR.LSE',   1),
    ('ASML.AS', 'yahoo', 'ASML.AS', 0),
    ('NESN.SW', 'yahoo', 'NESN.SW', 0),
    ('NOVN.SW', 'yahoo', 'NOVN.SW', 0),
    ('7203.T',  'yahoo', '7203.T',  0)
)
INSERT INTO market_instrument_source (instrument_id, provider_id, provider_symbol, position)
SELECT i.id, p.id, c.provider_symbol, c.position
FROM market_instrument i
JOIN chain c ON c.instrument_symbol = i.symbol
JOIN market_provider p ON p.name = c.provider_name
ON CONFLICT (instrument_id, position) DO NOTHING;

-- Exchange session per instrument (the intraday-close gate): IANA zone + local close time.
-- The collect handler will not fetch while a session is still open — a morning fetch used to
-- store the intraday print as the day's close and the 24h cooldown then hid the real close.
-- Close times are exchange general knowledge, NOT re-verified per exchange on this date; the
-- gate only needs them roughly right (the publish lag adds the real buffer). NULL = ungated:
--   * XAU/XAG — ECB reference rates; a morning fetch returns the previous reference under its
--     own quote_date (idempotent upsert), so there is nothing to corrupt.
--   * BZ.F/CL.F — CME settlement times not verified; left ungated rather than guessed.
-- Idempotent: safe to re-run, and this block is what patches an existing volume.
UPDATE market_instrument i
SET market_tz = v.tz, market_close = v.close::time
FROM (VALUES
  ('^GSPC',  'America/New_York',   '16:00'),
  ('^IXIC',  'America/New_York',   '16:00'),
  ('^DJI',   'America/New_York',   '16:00'),
  ('^FCHI',  'Europe/Paris',       '17:30'),
  ('^GDAXI', 'Europe/Berlin',      '17:30'),
  ('^FTSE',  'Europe/London',      '16:30'),
  ('^N225',  'Asia/Tokyo',         '15:00'),
  ('^HSI',   'Asia/Hong_Kong',     '16:00'),
  ('AAPL',   'America/New_York',   '16:00'),
  ('MSFT',   'America/New_York',   '16:00'),
  ('GOOGL',  'America/New_York',   '16:00'),
  ('NVDA',   'America/New_York',   '16:00'),
  ('AMZN',   'America/New_York',   '16:00'),
  ('META',   'America/New_York',   '16:00'),
  ('MC.PA',  'Europe/Paris',       '17:30'),
  ('TTE.PA', 'Europe/Paris',       '17:30'),
  ('SAP.DE', 'Europe/Berlin',      '17:30'),
  ('ASML.AS','Europe/Amsterdam',   '17:30'),
  ('NESN.SW','Europe/Zurich',      '17:30'),
  ('NOVN.SW','Europe/Zurich',      '17:30'),
  ('HSBA.L', 'Europe/London',      '16:30'),
  ('RR.L',   'Europe/London',      '16:30'),
  ('7203.T', 'Asia/Tokyo',         '15:00')
  -- XAU, XAG, BZ.F, CL.F: intentionally absent → ungated (see comment above)
) AS v(symbol, tz, close)
WHERE i.symbol = v.symbol;