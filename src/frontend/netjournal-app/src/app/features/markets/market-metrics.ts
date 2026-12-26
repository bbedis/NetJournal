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
  } else if (range === '1Y') {
    from.setUTCFullYear(from.getUTCFullYear() - 1);
  } else {
    from.setUTCFullYear(from.getUTCFullYear() - 5);
  }
  return { from: isoDate(from), to: isoDate(today) };
}

/**
 * The window to fetch. Always at least a year wide, so the 1 Month and 1 Year columns keep a
 * base even when the chart is showing 1M — otherwise switching range would blank them.
 */
export function fetchWindow(range: MarketRange, today: Date): { from: string; to: string } {
  const year = rangeWindow('1Y', today);
  const wanted = rangeWindow(range, today);
  return wanted.from < year.from ? wanted : year;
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