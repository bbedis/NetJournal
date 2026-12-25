import {
  dayChange,
  groupByContinent,
  rebasePct,
  sparklinePoints,
  toRows,
} from './market-metrics';
import { MarketInstrument, MarketQuote } from '@shared/models/market.model';

const instrument = (id: string, symbol: string, continent: string | null): MarketInstrument => ({
  id,
  symbol,
  name: symbol,
  kind: 'stock',
  continent,
  country: null,
  currency: 'USD',
  providerId: 'tiingo',
  fetchFrequency: 'daily',
  enabled: true,
  lastFetchedAt: null,
  nextAttemptAt: null,
});

const quote = (instrumentId: string, date: string, close: number): MarketQuote => ({
  id: `${instrumentId}-${date}`,
  instrumentId,
  quoteDate: date,
  open: close,
  high: close,
  low: close,
  close,
  volume: 1000,
  currency: 'USD',
  provider: 'tiingo',
  collectedAt: `${date}T00:00:00Z`,
});

describe('market-metrics', () => {
  describe('dayChange', () => {
    it('returns nulls with fewer than two quotes', () => {
      expect(dayChange([])).toEqual({ change: null, pct: null });
      expect(dayChange([quote('i', '2026-06-01', 10)])).toEqual({ change: null, pct: null });
    });

    it('computes the last-minus-previous close and its per-cent', () => {
      const result = dayChange([
        quote('i', '2026-06-01', 100),
        quote('i', '2026-06-02', 105),
      ]);
      expect(result.change).toBeCloseTo(5, 6);
      expect(result.pct).toBeCloseTo(5, 6);
    });

    it('reports the absolute move with a null per-cent on a zero previous close', () => {
      const result = dayChange([
        quote('i', '2026-06-01', 0),
        quote('i', '2026-06-02', 7),
      ]);
      expect(result.change).toBe(7);
      expect(result.pct).toBeNull();
    });
  });

  describe('rebasePct', () => {
    it('is empty for no quotes', () => {
      expect(rebasePct([])).toEqual([]);
    });

    it('rebases every close to per-cent of the first close', () => {
      const result = rebasePct([
        quote('i', '2026-06-01', 200),
        quote('i', '2026-06-02', 210),
        quote('i', '2026-06-03', 180),
      ]);
      expect(result).toEqual([
        { date: '2026-06-01', pct: 0 },
        { date: '2026-06-02', pct: 5 },
        { date: '2026-06-03', pct: -10 },
      ]);
    });

    it('is empty when the first close is zero', () => {
      expect(rebasePct([quote('i', '2026-06-01', 0)])).toEqual([]);
    });
  });

  describe('toRows', () => {
    it('sorts quotes ascending and derives the spark from the tail', () => {
      const rows = toRows([instrument('i1', 'AAPL', 'North America')], {
        i1: [
          quote('i1', '2026-06-03', 30),
          quote('i1', '2026-06-01', 10),
          quote('i1', '2026-06-02', 20),
        ],
      });
      expect(rows.length).toBe(1);
      expect(rows[0].quotes.map((q) => q.quoteDate)).toEqual([
        '2026-06-01',
        '2026-06-02',
        '2026-06-03',
      ]);
      expect(rows[0].last?.close).toBe(30);
      expect(rows[0].change).toBeCloseTo(10, 6);
      expect(rows[0].spark).toEqual([10, 20, 30]);
    });

    it('handles an instrument with no quotes', () => {
      const rows = toRows([instrument('i1', 'AAPL', 'North America')], {});
      expect(rows[0].last).toBeNull();
      expect(rows[0].change).toBeNull();
      expect(rows[0].spark).toEqual([]);
    });
  });

  describe('groupByContinent', () => {
    it('orders known continents first, then the rest alphabetically', () => {
      const rows = toRows(
        [
          instrument('a', 'AAA', 'Europe'),
          instrument('b', 'BBB', 'Global'),
          instrument('c', 'CCC', 'North America'),
          instrument('d', 'DDD', 'Asia'),
          instrument('e', 'EEE', 'Other'),
        ],
        {},
      );
      const continents = groupByContinent(rows).map((g) => g.continent);
      expect(continents).toEqual(['North America', 'Europe', 'Asia', 'Global', 'Other']);
    });

    it('buckets a missing continent under Other', () => {
      const rows = toRows([instrument('a', 'AAA', null)], {});
      expect(groupByContinent(rows).map((g) => g.continent)).toEqual(['Other']);
    });
  });

  describe('sparklinePoints', () => {
    it('returns an empty string with fewer than two points', () => {
      expect(sparklinePoints([], 100, 20)).toBe('');
      expect(sparklinePoints([5], 100, 20)).toBe('');
    });

    it('maps the series to a normalised polyline, min at the bottom', () => {
      expect(sparklinePoints([0, 10], 100, 20)).toBe('0.0,20.0 100.0,0.0');
    });

    it('draws a flat line when every value is equal', () => {
      expect(sparklinePoints([5, 5, 5], 100, 20)).toBe('0.0,20.0 50.0,20.0 100.0,20.0');
    });
  });
});