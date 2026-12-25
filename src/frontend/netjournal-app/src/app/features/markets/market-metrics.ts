import { MarketInstrument, MarketQuote } from '../../shared/models/market.model';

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
  /** Last SPARK_POINTS closes, oldest first — for the tile sparkline. */
  spark: number[];
}

export const SPARK_POINTS = 30;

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
    return {
      instrument,
      quotes,
      last: quotes.length > 0 ? quotes[quotes.length - 1] : null,
      change,
      changePct: pct,
      spark: quotes.slice(-SPARK_POINTS).map(q => q.close),
    };
  });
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