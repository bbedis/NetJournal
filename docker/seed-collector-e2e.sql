-- Collector registry seed — E2E stack (docker-compose.e2e.full.yml).
--
-- Exactly the nine REAL feeds the e2e cycle uses, and nothing else: the serial
-- local-LLM pass stays finite because the source list is bounded here rather than
-- by Collector__Sources__Count, which stopped working when the list moved into the
-- database. Generated from the compose env block so the URLs cannot drift.
--
-- All nine are RSS with no provider, so there is no quota to spend and no cadence:
-- each is polled every cycle, exactly as before.
--
-- Applied by /docker-entrypoint-initdb.d in alphabetical order — init-db.sql, then
-- this file, then seed-market.sql — on an EMPTY data dir only.

INSERT INTO collector_source (type, url, name, rate_limit, provider_id) VALUES
  ('rss', 'https://news.google.com/rss/headlines/section/topic/BUSINESS?hl=en-US&gl=US&ceid=US:en', 'Google News Business', 10, NULL),
  ('rss', 'https://www.lemonde.fr/economie/rss_full.xml', 'Le Monde Économie', 5, NULL),
  ('rss', 'https://www.bfmtv.com/rss/economie/', 'BFM Business Économie', 5, NULL),
  ('rss', 'https://www.franceinfo.fr/economie.rss', 'France Info Économie', 5, NULL),
  ('rss', 'https://www.franceinfo.fr/titres.rss', 'France Info À la une', 5, NULL),
  ('rss', 'https://search.cnbc.com/rs/search/combinedcms/view.xml?partnerId=wrss01&id=10000664', 'CNBC Finance', 5, NULL),
  ('rss', 'https://feeds.finance.yahoo.com/rss/2.0/headline?s=AAPL&region=US&lang=en-US', 'Yahoo Finance (AAPL)', 5, NULL),
  ('rss', 'https://www.ft.com/rss/home/international', 'FT Home', 5, NULL),
  ('rss', 'https://fr.investing.com/rss/news.rss', 'Investing.com FR', 5, NULL)
ON CONFLICT (url) DO NOTHING;
