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

/** One source link the writer cited. `newsRefs` is stored as jsonb, not as a relation. */
export interface MarketNewsRef {
  url: string;
  title?: string;
}

/** The instrument an article was written about. `instruments` is stored as jsonb. */
export interface MarketArticleInstrument {
  symbol: string;
  name?: string;
}

/**
 * One row of the home page rail: a published note plus the move that made it newsworthy.
 *
 * `movePct` is the subject's day-over-close change **on the session the note is about**, not
 * today's — an article written about 17 December is a snapshot of 17 December. It is fixed
 * history and identical for the EN and the FR row of a subject, which is what lets the language
 * switcher change the words without changing which notes are listed.
 */
export interface ArticleSubject {
  article: MarketArticle;
  symbol: string;
  /** "2026-12-18" — the session the note is about. */
  sessionDate: string;
  /** In per-cent, signed. The rail only ever carries rows whose absolute value clears the bar. */
  movePct: number;
}

/**
 * An LLM-written article. `body` is HTML; `instruments` and `newsRefs` arrive as JSON *strings*
 * because the API serializes the jsonb columns verbatim — parse them before use.
 */
export interface MarketArticle {
  id: string;
  topicKey: string;
  language: 'en' | 'fr';
  title: string;
  body: string;
  status: string;
  model: string;
  instruments: string;
  newsRefs: string;
  publishedAt: string | null;
  regeneratingAt: string | null;
}