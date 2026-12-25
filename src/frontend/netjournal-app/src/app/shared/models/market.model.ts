// Mirrors the NetJournal.Market domain records as serialized by the API (camelCase).
// Same shapes the admin console declares in its market-api.service.ts.

export interface MarketInstrument {
  id: string;
  symbol: string;
  name: string;
  kind: string; // index | commodity | stock
  continent: string | null;
  country: string | null;
  currency: string | null;
  providerId: string;
  fetchFrequency: string;
  enabled: boolean;
  lastFetchedAt: string | null;
  nextAttemptAt: string | null;
}

export interface MarketQuote {
  id: string;
  instrumentId: string;
  quoteDate: string; // YYYY-MM-DD
  open: number | null;
  high: number | null;
  low: number | null;
  close: number;
  volume: number | null;
  currency: string | null;
  provider: string;
  collectedAt: string;
}