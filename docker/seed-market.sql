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
--                page lists no indices and no commodity market data. PROBE-CONFIRMED 2026-12-28:
--                time_series for BNP (Euronext Paris) and 4BNP (Milan) both answer 404 "available
--                starting with the Pro or Venture plan" — European equities are paid. symbol_search
--                (reference data) still answers on the free key. Enabled, unplaced.
--   alphavantage 25/day free. GLOBAL_QUOTE answers BNP.PAR (probed 2026-12-28: HTTP 200 with
--                price/volume) — but the wrapper implements TIME_SERIES_DAILY only; a GLOBAL_QUOTE
--                path would be new code, and GLOBAL_QUOTE is a latest quote (no daily history).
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
-- RESOLVED 2026-12-28 (live probes with the .env keys): FMP ^FCHI and ^GDAXI both answer
--   HTTP 402 "not available under your current subscription" — the free tier does not cover
--   European indices (the 12-16 empty bodies were a premium rejection, not throttling). FMP
--   BNP.PA answers 402 too: non-US equities are premium. Alpaca BNP.PA answers HTTP 200 with
--   bars:null (the free IEX feed is US-only; AAPL returns real bars). EODHD remains the only
--   viable secondary source for European symbols.
--
-- ADDED 2026-12-28 — twenty-five European instruments in two batches (9, then 16: banks,
-- indices, blue chips), Yahoo-only chains, universe 27 → 52. Each symbol was verified live
-- on Yahoo the same day (HTTP 200 + a closing price). Spellings that 404'd were NOT seeded:
-- IBEX.MC (the IBEX 35 is ^IBEX), ING.AS, ^SX6P/^SXXP (STOXX Europe 600), ^OMX30 (Stockholm).
-- EODHD fallbacks deferred: its 20/day budget had 15 used when batch 2 landed and 404s
-- count — spellings get verified on a fresh quota day, then added as position-1 rows.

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
  ('alpaca',       'https://data.alpaca.markets',          'ALPACA_API_KEY_ID',      200,  NULL, NULL, TRUE),
  -- Sparcero MiFID II: 50,000 requests/day free (read off the live x-ratelimit headers on
  -- 2026-12-28: 49,999 remaining after one call). EU/UK delayed (~15 min) prices, equities
  -- only — no indices, no Switzerland. provider_symbol is MIC:ISIN, not a ticker: Sparcero
  -- identifies instruments by ISIN + operating MIC. History from ~Sept 2025. Attribution
  -- "Market data by Sparcero" is required wherever this data is displayed (free plan).
  ('sparcero',     'https://mifid.sparcero.com/api/1.0',    'SPARCERO_API_KEY',       NULL, 50000, NULL, TRUE)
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

-- 2026-12-28: Sparcero promoted to the primary source for the 23 EU/UK equities it covers
-- (50,000/day official vs yahoo's unofficial no-quota). Two idempotent migrations for volumes
-- seeded before this change: flip market_instrument.provider_id (the documented position-0
-- entry) from yahoo to sparcero, and reposition the chains — sparcero 0, yahoo 1, eodhd 2.
-- On a fresh volume both are no-ops and the INSERTs below create the new layout directly.
UPDATE market_instrument
   SET provider_id = (SELECT id FROM market_provider WHERE name = 'sparcero')
 WHERE symbol IN ('BNP.PA','GLE.PA','ACA.PA','AIR.PA','SU.PA','RMS.PA','MC.PA','TTE.PA','SAN.PA',
                  'DBK.DE','SAP.DE','SIE.DE','BARC.L','AZN.L','SHEL.L','HSBA.L','RR.L',
                  'ISP.MI','UCG.MI','SAN.MC','BBVA.MC','ASML.AS','NOVO-B.CO')
   AND provider_id = (SELECT id FROM market_provider WHERE name = 'yahoo');

-- Clear the promoted instruments' chains so the INSERT below recreates them at the new
-- positions. A position-swap UPDATE collides mid-statement (yahoo 0->1 while sparcero is
-- still at 1 trips the (instrument_id, position) unique key), so delete-then-reinsert is
-- the collision-free way to re-order. Scoped to instruments that already carry a sparcero
-- row and to the three providers involved — nothing else is touched.
DELETE FROM market_instrument_source
 WHERE provider_id IN (SELECT id FROM market_provider WHERE name IN ('sparcero', 'yahoo', 'eodhd'))
   AND instrument_id IN (
     SELECT DISTINCT s.instrument_id
     FROM market_instrument_source s
     JOIN market_provider p ON p.id = s.provider_id
     WHERE p.name = 'sparcero'
   );

-- The curated universe (spec §3). provider_id is the position-0 entry of the chain below.
WITH p(name) AS (
  SELECT 'frankfurter' UNION ALL SELECT 'eodhd' UNION ALL SELECT 'tiingo' UNION ALL SELECT 'yahoo' UNION ALL SELECT 'sparcero'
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
  -- European indices added 2026-12-28 — Yahoo-only; EODHD .INDX spellings for these are
  -- unverified, and nothing may depend on an unverified spelling.
  ('^STOXX50E','EURO STOXX 50',    'index', 'Europe', NULL, 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('FTSEMIB.MI','FTSE MIB',        'index', 'Europe', NULL, 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('^IBEX',    'IBEX 35',          'index', 'Europe', NULL, 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('^AEX',     'AEX',              'index', 'Europe', NULL, 'EUR', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  -- Second batch 2026-12-28: three more European indices, Yahoo-only (verified live)
  ('^SSMI',    'Swiss Market Index','index', 'Europe', NULL, 'CHF', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('^FTMC',    'FTSE 250',          'index', 'Europe', NULL, 'GBP', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('^OMXC25',  'OMX Copenhagen 25', 'index', 'Europe', NULL, 'DKK', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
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
  -- Non-US equities. Sparcero primary for the six it covers (EU/UK, ISIN+MIC identified);
  -- Switzerland (NESN/NOVN) stays yahoo — Sparcero has no CH venues.
  ('MC.PA',   'LVMH',                 'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('TTE.PA',  'TotalEnergies',        'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('SAP.DE',  'SAP SE',               'stock', 'Europe', 'DE', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('ASML.AS', 'ASML Holding',         'stock', 'Europe', 'NL', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('NESN.SW', 'Nestlé',               'stock', 'Europe', 'CH', 'CHF', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('NOVN.SW', 'Novartis',             'stock', 'Europe', 'CH', 'CHF', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  ('HSBA.L',  'HSBC Holdings',        'stock', 'Europe', 'UK', 'GBP', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('RR.L',    'Rolls-Royce Holdings', 'stock', 'Europe', 'UK', 'GBP', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  -- European banks added 2026-12-28 — Sparcero primary (each verified live that day); UBS
  -- stays yahoo (Switzerland, no CH venues)
  ('BNP.PA',  'BNP Paribas',          'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('GLE.PA',  'Société Générale',     'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('DBK.DE',  'Deutsche Bank',        'stock', 'Europe', 'DE', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('SAN.MC',  'Banco Santander',      'stock', 'Europe', 'ES', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('UBSG.SW', 'UBS Group',            'stock', 'Europe', 'CH', 'CHF', (SELECT id FROM prov WHERE name='yahoo'), 'daily', TRUE),
  -- Second batch 2026-12-28: more European banks and blue chips, Sparcero primary (verified
  -- live on both sources the same day)
  ('BARC.L',   'Barclays',             'stock', 'Europe', 'UK', 'GBP', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('ACA.PA',   'Crédit Agricole',      'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('ISP.MI',   'Intesa Sanpaolo',      'stock', 'Europe', 'IT', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('UCG.MI',   'UniCredit',            'stock', 'Europe', 'IT', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('BBVA.MC',  'BBVA',                 'stock', 'Europe', 'ES', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('SIE.DE',   'Siemens',              'stock', 'Europe', 'DE', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('AIR.PA',   'Airbus',               'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('AZN.L',    'AstraZeneca',          'stock', 'Europe', 'UK', 'GBP', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('NOVO-B.CO','Novo Nordisk',         'stock', 'Europe', 'DK', 'DKK', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('SHEL.L',   'Shell',                'stock', 'Europe', 'UK', 'GBP', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('SU.PA',    'Schneider Electric',   'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('SAN.PA',   'Sanofi',               'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
  ('RMS.PA',   'Hermès',               'stock', 'Europe', 'FR', 'EUR', (SELECT id FROM prov WHERE name='sparcero'), 'daily', TRUE),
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
    -- Non-US equities: Sparcero first (50k/day official, ISIN+MIC identified), Yahoo the
    -- fallback, EODHD third where its exchange code is documented (pending a fresh-quota-day
    -- re-verification). Each ISIN was resolved live 2026-12-28 via mapper.sparcero.com
    -- (ticker+mic -> ISIN, unambiguous) — nothing here is from memory. provider_symbol is
    -- MIC:ISIN because Sparcero has no ticker endpoint for quotes. Switzerland
    -- (NESN.SW/NOVN.SW/UBSG.SW) stays yahoo-only — no CH venues. Indices stay yahoo —
    -- Sparcero is equities only. Rolls-Royce: XLON lists it as "RR/" (2025 rebrand) — the
    -- ticker lookup 404s on the slash, so its ISIN came via /isin/GB00B63H8491.
    ('MC.PA',   'sparcero','XPAR:FR0000121014',0), ('MC.PA',   'yahoo', 'MC.PA',   1), ('MC.PA',   'eodhd', 'MC.PA',    2),
    ('TTE.PA',  'sparcero','XPAR:FR0000120271',0), ('TTE.PA',  'yahoo', 'TTE.PA',  1), ('TTE.PA',  'eodhd', 'TTE.PA',   2),
    ('SAP.DE',  'sparcero','XETR:DE0007164600',0), ('SAP.DE',  'yahoo', 'SAP.DE',  1), ('SAP.DE',  'eodhd', 'SAP.XETRA',2),
    ('HSBA.L',  'sparcero','XLON:GB0005405286',0), ('HSBA.L',  'yahoo', 'HSBA.L',  1), ('HSBA.L',  'eodhd', 'HSBA.LSE', 2),
    ('RR.L',    'sparcero','XLON:GB00B63H8491',0), ('RR.L',    'yahoo', 'RR.L',    1), ('RR.L',    'eodhd', 'RR.LSE',   2),
    ('ASML.AS', 'sparcero','XAMS:NL0010273215',0), ('ASML.AS', 'yahoo', 'ASML.AS', 1),
    ('NESN.SW', 'yahoo', 'NESN.SW', 0),
    ('NOVN.SW', 'yahoo', 'NOVN.SW', 0),
    ('7203.T',  'yahoo', '7203.T',  0),
    -- European banks & indices added 2026-12-28: the four banks are Sparcero-first (verified
    -- live on both the same day); UBS and the five indices stay yahoo-only. IBEX.MC 404s,
    -- the IBEX 35 is spelled ^IBEX.
    ('BNP.PA',     'sparcero','XPAR:FR0000131104',0), ('BNP.PA',     'yahoo', 'BNP.PA',     1),
    ('GLE.PA',     'sparcero','XPAR:FR0000130809',0), ('GLE.PA',     'yahoo', 'GLE.PA',     1),
    ('DBK.DE',     'sparcero','XETR:DE0005140008',0), ('DBK.DE',     'yahoo', 'DBK.DE',     1),
    ('SAN.MC',     'sparcero','BMEX:ES0113900J37',0), ('SAN.MC',     'yahoo', 'SAN.MC',     1),
    ('UBSG.SW',    'yahoo', 'UBSG.SW',    0),
    ('^STOXX50E',  'yahoo', '^STOXX50E',  0),
    ('FTSEMIB.MI', 'yahoo', 'FTSEMIB.MI', 0),
    ('^IBEX',      'yahoo', '^IBEX',      0),
    ('^AEX',       'yahoo', '^AEX',       0),
    -- Second batch 2026-12-28: the thirteen blue chips are Sparcero-first (verified live on
    -- both the same day); the three indices stay yahoo-only.
    ('BARC.L',     'sparcero','XLON:GB0031348658',0), ('BARC.L',     'yahoo', 'BARC.L',     1),
    ('ACA.PA',     'sparcero','XPAR:FR0000045072',0), ('ACA.PA',     'yahoo', 'ACA.PA',     1),
    ('ISP.MI',     'sparcero','XMIL:IT0000072618',0), ('ISP.MI',     'yahoo', 'ISP.MI',     1),
    ('UCG.MI',     'sparcero','XMIL:IT0005239360',0), ('UCG.MI',     'yahoo', 'UCG.MI',     1),
    ('BBVA.MC',    'sparcero','BMEX:ES0113211835',0), ('BBVA.MC',    'yahoo', 'BBVA.MC',    1),
    ('SIE.DE',     'sparcero','XETR:DE0007236101',0), ('SIE.DE',     'yahoo', 'SIE.DE',     1),
    ('AIR.PA',     'sparcero','XPAR:NL0000235190',0), ('AIR.PA',     'yahoo', 'AIR.PA',     1),
    ('AZN.L',      'sparcero','XLON:GB0009895292',0), ('AZN.L',      'yahoo', 'AZN.L',      1),
    ('NOVO-B.CO',  'sparcero','XCSE:DK0062498333',0), ('NOVO-B.CO',  'yahoo', 'NOVO-B.CO',  1),
    ('SHEL.L',     'sparcero','XLON:GB00BP6MXD84',0), ('SHEL.L',     'yahoo', 'SHEL.L',     1),
    ('SU.PA',      'sparcero','XPAR:FR0000121972',0), ('SU.PA',      'yahoo', 'SU.PA',      1),
    ('SAN.PA',     'sparcero','XPAR:FR0000120578',0), ('SAN.PA',     'yahoo', 'SAN.PA',     1),
    ('RMS.PA',     'sparcero','XPAR:FR0000052292',0), ('RMS.PA',     'yahoo', 'RMS.PA',     1),
    ('^SSMI',      'yahoo', '^SSMI',      0),
    ('^FTMC',      'yahoo', '^FTMC',      0),
    ('^OMXC25',    'yahoo', '^OMXC25',    0)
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
  ('7203.T', 'Asia/Tokyo',         '15:00'),
  -- Added 2026-12-28. FTSEMIB.MI is gated at 17:30 Rome — the Italian close is commonly given
  -- as 17:00 CET but was not re-verified; gating LATE is the safe side (a fetch never lands
  -- before the real close), same reasoning as the file's other un-re-verified times.
  ('BNP.PA',    'Europe/Paris',     '17:30'),
  ('GLE.PA',    'Europe/Paris',     '17:30'),
  ('DBK.DE',    'Europe/Berlin',    '17:30'),
  ('SAN.MC',    'Europe/Madrid',    '17:30'),
  ('UBSG.SW',   'Europe/Zurich',    '17:30'),
  ('^STOXX50E', 'Europe/Paris',     '17:30'),
  ('FTSEMIB.MI','Europe/Rome',      '17:30'),
  ('^IBEX',     'Europe/Madrid',    '17:30'),
  ('^AEX',      'Europe/Amsterdam', '17:30'),
  -- Second batch 2026-12-28. ^OMXC25/NOVO-B.CO gated at 17:00 Copenhagen (Nasdaq Copenhagen's
  -- close, not re-verified); ISP.MI/UCG.MI at 17:30 Rome on the same late-side reasoning as
  -- FTSEMIB.MI above.
  ('BARC.L',    'Europe/London',      '16:30'),
  ('ACA.PA',    'Europe/Paris',       '17:30'),
  ('ISP.MI',    'Europe/Rome',        '17:30'),
  ('UCG.MI',    'Europe/Rome',        '17:30'),
  ('BBVA.MC',   'Europe/Madrid',      '17:30'),
  ('SIE.DE',    'Europe/Berlin',      '17:30'),
  ('AIR.PA',    'Europe/Paris',       '17:30'),
  ('AZN.L',     'Europe/London',      '16:30'),
  ('NOVO-B.CO', 'Europe/Copenhagen',  '17:00'),
  ('SHEL.L',    'Europe/London',      '16:30'),
  ('SU.PA',     'Europe/Paris',       '17:30'),
  ('SAN.PA',    'Europe/Paris',       '17:30'),
  ('RMS.PA',    'Europe/Paris',       '17:30'),
  ('^SSMI',     'Europe/Zurich',      '17:30'),
  ('^FTMC',     'Europe/London',      '16:30'),
  ('^OMXC25',   'Europe/Copenhagen',  '17:00')
  -- XAU, XAG, BZ.F, CL.F: intentionally absent → ungated (see comment above)
) AS v(symbol, tz, close)
WHERE i.symbol = v.symbol;