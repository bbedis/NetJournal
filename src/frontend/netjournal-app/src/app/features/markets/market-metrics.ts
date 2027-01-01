import {
  MarketArticle,
  MarketArticleInstrument,
  MarketInstrument,
  MarketNewsRef,
  MarketQuote,
} from '../../shared/models/market.model';

// Pure helpers for the Markets page — no Angular, no HTTP, so the money math is unit-testable.

export interface InstrumentRow {
  instrument: MarketInstrument;
  /** Ascending by quoteDate. */
  quotes: MarketQuote[];
  last: MarketQuote | null;
  /** Last close minus previous close; null with fewer than two quotes. */
  change: number | null;
  /** change / previous close, in per-cent; null with fewer than two quotes. */
  changePct: number | null;
  /** % move over the last calendar month; null until a month of history is stored. */
  monthPct: number | null;
  /** % move over the last year; null until a year of history is stored. */
  yearPct: number | null;
  /** Last SPARK_POINTS closes, oldest first — for the tile sparkline. */
  spark: number[];
}

export const SPARK_POINTS = 30;

export type MarketRange = '1M' | '6M' | 'YTD' | '1Y' | '5Y';

export const RANGES: readonly MarketRange[] = ['1M', '6M', 'YTD', '1Y', '5Y'];

/** Columns the board can be sorted by. */
export type SortColumn = 'symbol' | 'name' | 'last' | 'change' | 'changePct' | 'monthPct' | 'yearPct';

/** First and last ISO day of the window a range covers, newest day included. */
export function rangeWindow(range: MarketRange, today: Date): { from: string; to: string } {
  const from = new Date(today);
  if (range === '1M') {
    from.setUTCMonth(from.getUTCMonth() - 1);
  } else if (range === '6M') {
    from.setUTCMonth(from.getUTCMonth() - 6);
  } else if (range === 'YTD') {
    from.setUTCMonth(0, 1);
    // YTD on Jan 1st would be a zero-width window (from === to), which the chart cannot draw.
    // Fall back to the previous year's full range — the standard financial convention.
    if (from.getUTCFullYear() === today.getUTCFullYear() && from.getTime() === today.getTime()) {
      from.setUTCFullYear(from.getUTCFullYear() - 1);
      from.setUTCMonth(0, 1);
    }
  } else if (range === '1Y') {
    from.setUTCFullYear(from.getUTCFullYear() - 1);
  } else {
    from.setUTCFullYear(from.getUTCFullYear() - 5);
  }
  return { from: isoDate(from), to: isoDate(today) };
}

/**
 * Slack under the year floor. The 1 Month / 1 Year columns measure back from the NEWEST stored
 * quote, which trails today by a day or more — weekends, exchange holidays, collection lag. An
 * anchored-on-today floor lands after that cutoff, so pctSince then reports "no history" for a
 * column whose data is in the database. Verified live: the nine North America instruments lost
 * their 1 Year figure to a one-day trail while the 43 that closed today kept theirs.
 */
const YEAR_FLOOR_SLACK_DAYS = 30;

/**
 * The window to fetch. Always at least a year plus the slack wide, so the 1 Month and 1 Year
 * columns keep a base even when the chart is showing 1M — otherwise switching range would blank
 * them, or blank them for whichever market happened to close last.
 */
export function fetchWindow(range: MarketRange, today: Date): { from: string; to: string } {
  const year = rangeWindow('1Y', today);
  const floor = new Date(`${year.from}T00:00:00Z`);
  floor.setUTCDate(floor.getUTCDate() - YEAR_FLOOR_SLACK_DAYS);
  const wanted = rangeWindow(range, today);
  return wanted.from < year.from ? wanted : { from: isoDate(floor), to: year.to };
}

/** Quotes on or after the chart's range start — the fetched window is wider than the chart. */
export function withinRange(quotes: MarketQuote[], from: string): MarketQuote[] {
  return quotes.filter(q => q.quoteDate >= from);
}

const CONTINENT_ORDER = ['North America', 'Europe', 'Asia', 'Global'];

export function dayChange(quotes: MarketQuote[]): { change: number | null; pct: number | null } {
  if (quotes.length < 2) return { change: null, pct: null };
  const prev = quotes[quotes.length - 2].close;
  const last = quotes[quotes.length - 1].close;
  if (prev === 0) return { change: last, pct: null };
  return { change: last - prev, pct: ((last - prev) / prev) * 100 };
}

/** Closes rebased to per-cent of the first close in the window — the Bloomberg comparison chart. */
export function rebasePct(quotes: MarketQuote[]): { date: string; pct: number }[] {
  if (quotes.length === 0) return [];
  const base = quotes[0].close;
  if (base === 0) return [];
  return quotes.map(q => ({ date: q.quoteDate, pct: ((q.close - base) / base) * 100 }));
}

export function toRows(
  instruments: MarketInstrument[],
  quotesByInstrument: Record<string, MarketQuote[]>,
): InstrumentRow[] {
  return instruments.map(instrument => {
    const quotes = [...(quotesByInstrument[instrument.id] ?? [])].sort((a, b) => a.quoteDate.localeCompare(b.quoteDate));
    const { change, pct } = dayChange(quotes);
    const last = quotes.length > 0 ? quotes[quotes.length - 1] : null;
    return {
      instrument,
      quotes,
      last,
      change,
      changePct: pct,
      monthPct: last ? pctSince(quotes, shiftMonths(last.quoteDate, 1)) : null,
      yearPct: last ? pctSince(quotes, shiftMonths(last.quoteDate, 12)) : null,
      spark: quotes.slice(-SPARK_POINTS).map(q => q.close),
    };
  });
}

/**
 * % move from the first close on or after `cutoff` to the newest close. Null when the stored
 * history does not reach back that far — a short window is the honest answer, not a guess.
 */
export function pctSince(quotes: MarketQuote[], cutoff: string): number | null {
  if (quotes.length < 2) return null;
  // The stored history must reach back to the cutoff. Otherwise the move is measured over a
  // shorter span than the column claims — a "1 Year" figure built from ten days of quotes
  // would read as a year's performance.
  if (quotes[0].quoteDate > cutoff) return null;
  const base = quotes.find(q => q.quoteDate >= cutoff);
  const last = quotes[quotes.length - 1];
  if (!base || base.close === 0 || base.id === last.id) return null;
  return ((last.close - base.close) / base.close) * 100;
}

function shiftMonths(dateIso: string, months: number): string {
  const date = new Date(`${dateIso}T00:00:00Z`);
  date.setUTCMonth(date.getUTCMonth() - months);
  return isoDate(date);
}

function isoDate(date: Date): string {
  return date.toISOString().slice(0, 10);
}

/** Rows ordered by a column, biggest move first when descending. Rows with no value sort last. */
export function sortRows(rows: InstrumentRow[], column: SortColumn, descending: boolean): InstrumentRow[] {
  const value = (row: InstrumentRow): number | string | null => {
    switch (column) {
      case 'symbol':
        return row.instrument.symbol;
      case 'name':
        return row.instrument.name;
      case 'last':
        return row.last?.close ?? null;
      case 'change':
        return row.change;
      case 'changePct':
        return row.changePct;
      case 'monthPct':
        return row.monthPct;
      case 'yearPct':
        return row.yearPct;
    }
  };
  const sign = descending ? -1 : 1;
  return [...rows].sort((a, b) => {
    const left = value(a);
    const right = value(b);
    if (left === null && right === null) return 0;
    if (left === null) return 1;
    if (right === null) return -1;
    if (typeof left === 'string' || typeof right === 'string') {
      return String(left).localeCompare(String(right)) * sign;
    }
    return (left - right) * sign;
  });
}

/** Biggest and smallest day movers, both ending with the newest session. Empty when nothing moved. */
export function performers(
  rows: InstrumentRow[],
  count: number,
): { top: InstrumentRow[]; bottom: InstrumentRow[] } {
  const moved = rows
    .filter(row => row.changePct !== null)
    .sort((a, b) => b.changePct! - a.changePct!);
  const top = moved.slice(0, count);
  const taken = new Set(top.map(row => row.instrument.id));
  const bottom = moved
    .filter(row => !taken.has(row.instrument.id))
    .slice(-count)
    .reverse();
  return { top, bottom };
}

// ---------------------------------------------------------------------------
// Articles. The two rails and the source list are all derived from one published
// list, so the selection rules live here rather than in the component.
// ---------------------------------------------------------------------------

/**
 * `instruments` and `newsRefs` are jsonb columns the API serializes verbatim, so they
 * arrive as strings. Malformed jsonb degrades to an empty list: a bad column must not
 * take the whole article page down.
 */
export function parseJsonArray<T>(raw: string | null | undefined): T[] {
  if (!raw) return [];
  try {
    const parsed = JSON.parse(raw);
    return Array.isArray(parsed) ? (parsed as T[]) : [];
  } catch {
    return [];
  }
}

export function articleInstruments(article: MarketArticle): MarketArticleInstrument[] {
  return parseJsonArray<MarketArticleInstrument>(article.instruments);
}

export function articleSources(article: MarketArticle): MarketNewsRef[] {
  return parseJsonArray<MarketNewsRef>(article.newsRefs).filter(ref => !!ref?.url);
}

/** The ticker the article was written about, taken from `topicKey` ("AMZN:2026-12-17"). */
export function articleSymbol(article: MarketArticle): string {
  return article.topicKey.split(':')[0] ?? article.topicKey;
}

/** The session the article is about, taken from `topicKey`. '' when the key carries no date. */
export function articleDate(article: MarketArticle): string {
  return article.topicKey.split(':')[1] ?? '';
}

/**
 * Order both language versions of a note share: newest session first, then the ticker
 * alphabetically. Deliberately NOT `publishedAt` — the model writes the EN and the FR pass
 * seconds apart and interleaved, so a publication-time sort makes the language switcher
 * change *which* articles are shown and not only their language. Subject date and symbol
 * are the same in both languages, so the two lists agree.
 */
function bySubjectThenSymbol(a: MarketArticle, b: MarketArticle): number {
  const byDate = articleDate(b).localeCompare(articleDate(a));
  return byDate !== 0 ? byDate : articleSymbol(a).localeCompare(articleSymbol(b));
}

/**
 * Siblings to show beside an article: the same ticker first, then the rest by subject date.
 * Only 5 of the 14 tickers currently have siblings, so the tail carries most pages.
 */
export function relatedArticles(
  all: MarketArticle[],
  current: MarketArticle,
  count: number,
): MarketArticle[] {
  const others = all.filter(a => a.id !== current.id);
  const symbol = articleSymbol(current);
  const same = others.filter(a => articleSymbol(a) === symbol).sort(bySubjectThenSymbol);
  const rest = others.filter(a => articleSymbol(a) !== symbol).sort(bySubjectThenSymbol);
  return [...same, ...rest].slice(0, count);
}

/**
 * Plain-text preview of an article body for a list item. The body is HTML, so tags go and
 * runs of whitespace collapse; the cut lands on a word boundary so the last word is never
 * half a word. Returns '' for a body that is markup only.
 */
export function excerpt(html: string, maxChars = 160): string {
  const text = html
    .replace(/<[^>]*>/g, ' ')
    .replace(/&nbsp;/gi, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  if (text.length <= maxChars) return text;
  const cut = text.slice(0, maxChars);
  const lastSpace = cut.lastIndexOf(' ');
  return `${(lastSpace > maxChars * 0.6 ? cut.slice(0, lastSpace) : cut).trimEnd()}…`;
}

/**
 * The two under the article. Deliberately disjoint from the rail: a reader who has just
 * been shown five should not see the same five repeated two screens down.
 */
export function alsoInteresting(
  all: MarketArticle[],
  current: MarketArticle,
  rail: MarketArticle[],
  count: number,
): MarketArticle[] {
  const shown = new Set([current.id, ...rail.map(a => a.id)]);
  return all.filter(a => !shown.has(a.id)).sort(bySubjectThenSymbol).slice(0, count);
}

export function groupByContinent(rows: InstrumentRow[]): { continent: string; rows: InstrumentRow[] }[] {
  const groups = new Map<string, InstrumentRow[]>();
  for (const row of rows) {
    const key = row.instrument.continent ?? 'Other';
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key)!.push(row);
  }
  const known = CONTINENT_ORDER.filter(c => groups.has(c)).map(c => ({ continent: c, rows: groups.get(c)! }));
  const rest = [...groups.entries()]
    .filter(([c]) => !CONTINENT_ORDER.includes(c))
    .sort(([a], [b]) => a.localeCompare(b))
    .map(([continent, rs]) => ({ continent, rows: rs }));
  return [...known, ...rest];
}

/**
 * SVG polygon points for the filled area under a sparkline: the series, then down the right
 * edge and back along the baseline. Empty when the line itself is (fewer than two points).
 */
export function sparkAreaPoints(values: number[], width: number, height: number): string {
  const line = sparklinePoints(values, width, height);
  return line ? `${line} ${width},${height} 0,${height}` : '';
}

/**
 * SVG polyline points for a tile sparkline: the series normalised into a width×height box,
 * oldest at the left, highest close at the top. Empty with fewer than two points (nothing
 * to draw); a flat series collapses to a horizontal line rather than dividing by zero.
 */
export function sparklinePoints(values: number[], width: number, height: number): string {
  if (values.length < 2) return '';
  const min = Math.min(...values);
  const max = Math.max(...values);
  const span = max - min || 1;
  const step = width / (values.length - 1);
  return values
    .map((value, index) => {
      const x = index * step;
      const y = height - ((value - min) / span) * height;
      return `${x.toFixed(1)},${y.toFixed(1)}`;
    })
    .join(' ');
}