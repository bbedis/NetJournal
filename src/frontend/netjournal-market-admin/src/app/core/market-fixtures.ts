import {
  MarketProvider,
  MarketInstrument,
  MarketQuote,
  MarketRun,
  MarketArticle,
} from './market-api.service';

// Test fixtures — plain factories, no external fixture library (Bogus is .NET-side).

export const providerFixture = (over: Partial<MarketProvider> = {}): MarketProvider => ({
  id: '11111111-1111-1111-1111-111111111111',
  name: 'yahoo',
  baseUrl: 'https://query1.finance.yahoo.com',
  authHeader: null,
  ratePerMin: 8,
  ratePerDay: 500,
  ratePerMonth: null,
  enabled: true,
  ...over,
});

export const instrumentFixture = (over: Partial<MarketInstrument> = {}): MarketInstrument => ({
  id: '22222222-2222-2222-2222-222222222222',
  symbol: '^GSPC',
  name: 'S&P 500',
  kind: 'index',
  continent: 'North America',
  country: 'US',
  currency: 'USD',
  providerId: '11111111-1111-1111-1111-111111111111',
  fetchFrequency: 'daily',
  enabled: true,
  lastFetchedAt: null,
  nextAttemptAt: null,
  ...over,
});

export const quoteFixture = (over: Partial<MarketQuote> = {}): MarketQuote => ({
  id: '33333333-3333-3333-3333-333333333333',
  instrumentId: '22222222-2222-2222-2222-222222222222',
  quoteDate: '2026-12-17',
  open: 6000,
  high: 6100,
  low: 5950,
  close: 6050.5,
  volume: 4000000000,
  currency: 'USD',
  provider: 'eodhd',
  collectedAt: '2026-12-17T18:00:00Z',
  ...over,
});

export const runFixture = (over: Partial<MarketRun> = {}): MarketRun => ({
  id: '44444444-4444-4444-4444-444444444444',
  runMode: 'collect',
  startedAt: '2026-12-17T06:00:00Z',
  finishedAt: '2026-12-17T06:02:00Z',
  status: 'succeeded',
  instrumentsTotal: 27,
  quotesWritten: 24,
  errors: '[]',
  ...over,
});

export const articleFixture = (over: Partial<MarketArticle> = {}): MarketArticle => ({
  id: '55555555-5555-5555-5555-555555555555',
  topicKey: 'BZ.F:2026-12-17',
  language: 'en',
  title: 'Oil prices fall 2.3%',
  // Markdown, not HTML — every stored body the API serves is markdown (see market-format.ts).
  body: '**CHAPEAU**  \nOil prices fell 2.3%.\n\n### CONTEXTE  \n- **Type**: commodity',
  status: 'draft',
  model: 'gpt-oss-20b',
  instruments: '["BZ.F"]',
  newsRefs: '[]',
  publishedAt: null,
  regeneratingAt: null,
  ...over,
});