import {
  dayChange,
  fetchWindow,
  groupByContinent,
  pctSince,
  performers,
  rangeWindow,
  rebasePct,
  sortRows,
  sparkAreaPoints,
  sparklinePoints,
  toRows,
  withinRange,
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

  describe('rangeWindow', () => {
    const today = new Date('2026-12-25T00:00:00Z');

    it('anchors every range on today, newest day included', () => {
      expect(rangeWindow('1M', today)).toEqual({ from: '2026-11-25', to: '2026-12-25' });
      expect(rangeWindow('6M', today)).toEqual({ from: '2026-06-25', to: '2026-12-25' });
      expect(rangeWindow('YTD', today)).toEqual({ from: '2026-01-01', to: '2026-12-25' });
      expect(rangeWindow('1Y', today)).toEqual({ from: '2025-12-25', to: '2026-12-25' });
      expect(rangeWindow('5Y', today)).toEqual({ from: '2021-12-25', to: '2026-12-25' });
    });
  });

  describe('fetchWindow', () => {
    const today = new Date('2026-12-25T00:00:00Z');

    it('widens a short range to a year so the 1 Month and 1 Year columns keep a base', () => {
      expect(fetchWindow('1M', today)).toEqual({ from: '2025-12-25', to: '2026-12-25' });
      expect(fetchWindow('6M', today)).toEqual({ from: '2025-12-25', to: '2026-12-25' });
      expect(fetchWindow('YTD', today)).toEqual({ from: '2025-12-25', to: '2026-12-25' });
    });

    it('leaves a range wider than a year alone', () => {
      expect(fetchWindow('5Y', today)).toEqual({ from: '2021-12-25', to: '2026-12-25' });
    });
  });

  describe('withinRange', () => {
    it('drops quotes older than the chart range start', () => {
      const quotes = [
        quote('i', '2025-01-01', 10),
        quote('i', '2026-12-01', 20),
        quote('i', '2026-12-20', 30),
      ];
      expect(withinRange(quotes, '2026-11-25').map((q) => q.quoteDate)).toEqual([
        '2026-12-01',
        '2026-12-20',
      ]);
    });
  });

  describe('pctSince', () => {
    const quotes = [
      quote('i', '2026-06-01', 100),
      quote('i', '2026-06-02', 110),
    ];

    it('measures from the first close on or after the cutoff to the newest close', () => {
      expect(pctSince(quotes, '2026-06-01')).toBeCloseTo(10, 6);
    });

    it('is null when the stored history does not reach the cutoff', () => {
      // Only ten days of quotes are stored today, so a year-back cutoff finds no base.
      expect(pctSince(quotes, '2025-06-01')).toBeNull();
    });

    it('is null when the cutoff lands on the newest quote, leaving nothing to compare', () => {
      expect(pctSince(quotes, '2026-06-02')).toBeNull();
    });

    it('is null with a single quote and on a zero base', () => {
      expect(pctSince([quote('i', '2026-06-01', 10)], '2026-01-01')).toBeNull();
      expect(
        pctSince([quote('i', '2026-06-01', 0), quote('i', '2026-06-02', 7)], '2026-01-01'),
      ).toBeNull();
    });
  });

  describe('sortRows', () => {
    const rows = toRows(
      [
        instrument('a', 'AAA', 'Europe'),
        instrument('b', 'BBB', 'Europe'),
        instrument('c', 'CCC', 'Europe'),
      ],
      {
        a: [quote('a', '2026-06-01', 10), quote('a', '2026-06-02', 12)],
        b: [quote('b', '2026-06-01', 30), quote('b', '2026-06-02', 27)],
        // c has no quotes at all: it must sort last in both directions.
      },
    );

    it('sorts numbers descending and puts rows with no value last', () => {
      const sorted = sortRows(rows, 'change', true);
      expect(sorted.map((r) => r.instrument.symbol)).toEqual(['AAA', 'BBB', 'CCC']);
    });

    it('sorts numbers ascending, still putting rows with no value last', () => {
      const sorted = sortRows(rows, 'change', false);
      expect(sorted.map((r) => r.instrument.symbol)).toEqual(['BBB', 'AAA', 'CCC']);
    });

    it('sorts symbols alphabetically', () => {
      expect(sortRows(rows, 'symbol', false).map((r) => r.instrument.symbol)).toEqual([
        'AAA',
        'BBB',
        'CCC',
      ]);
    });
  });

  describe('performers', () => {
    const rows = toRows(
      [
        instrument('a', 'AAA', 'Europe'),
        instrument('b', 'BBB', 'Europe'),
        instrument('c', 'CCC', 'Europe'),
        instrument('d', 'DDD', 'Europe'),
      ],
      {
        a: [quote('a', '2026-06-01', 100), quote('a', '2026-06-02', 110)],
        b: [quote('b', '2026-06-01', 100), quote('b', '2026-06-02', 95)],
        c: [quote('c', '2026-06-01', 100), quote('c', '2026-06-02', 101)],
        d: [quote('d', '2026-06-01', 100), quote('d', '2026-06-02', 90)],
      },
    );

    it('lists the biggest and smallest movers, biggest first', () => {
      const { top, bottom } = performers(rows, 2);
      expect(top.map((r) => r.instrument.symbol)).toEqual(['AAA', 'CCC']);
      // Worst first: DDD (-10%) ahead of BBB (-5%).
      expect(bottom.map((r) => r.instrument.symbol)).toEqual(['DDD', 'BBB']);
    });

    it('never repeats an instrument across both lists', () => {
      const { top, bottom } = performers(rows, 3);
      const overlap = top
        .map((r) => r.instrument.id)
        .filter((id) => bottom.some((r) => r.instrument.id === id));
      expect(overlap).toEqual([]);
    });

    it('is empty when nothing has a day move', () => {
      const { top, bottom } = performers(toRows([instrument('a', 'AAA', 'Europe')], {}), 5);
      expect(top).toEqual([]);
      expect(bottom).toEqual([]);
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

  describe('sparkAreaPoints', () => {
    it('closes the line down to the baseline so it can be filled', () => {
      expect(sparkAreaPoints([0, 10], 100, 20)).toBe('0.0,20.0 100.0,0.0 100,20 0,20');
    });

    it('is empty when the line itself is', () => {
      expect(sparkAreaPoints([], 100, 20)).toBe('');
      expect(sparkAreaPoints([5], 100, 20)).toBe('');
    });
  });
});