import { renderArticleBody, runDuration, runErrorCount, sessionMovePct } from './market-format';
import { quoteFixture, runFixture } from './market-fixtures';

describe('sessionMovePct', () => {
  // The pair that produced a "+9913.16 %" note: a pence close read against a pound one.
  const closes = [
    quoteFixture({ quoteDate: '2026-12-29', close: 12.154 }),
    quoteFixture({ quoteDate: '2026-12-30', close: 1217.0 }),
  ];

  it('reads the session close against the session before it', () => {
    expect(sessionMovePct(closes, '2026-12-30')).toBeCloseTo(9913.16, 2);
  });

  it('sorts before comparing, so the order the API returned does not matter', () => {
    expect(sessionMovePct([...closes].reverse(), '2026-12-30')).toBeCloseTo(9913.16, 2);
  });

  it('is null when the session has no close, or no earlier one to compare with', () => {
    expect(sessionMovePct(closes, '2026-12-31')).toBeNull();
    expect(sessionMovePct([closes[1]], '2026-12-30')).toBeNull();
    expect(sessionMovePct([], '2026-12-30')).toBeNull();
  });

  it('is null rather than a divide-by-zero when the earlier close is zero', () => {
    expect(
      sessionMovePct(
        [
          quoteFixture({ quoteDate: '2026-12-29', close: 0 }),
          quoteFixture({ quoteDate: '2026-12-30', close: 12.17 }),
        ],
        '2026-12-30',
      ),
    ).toBeNull();
  });

  it('is signed, so a fall reads as a fall', () => {
    expect(
      sessionMovePct(
        [
          quoteFixture({ quoteDate: '2026-12-29', close: 100 }),
          quoteFixture({ quoteDate: '2026-12-30', close: 90 }),
        ],
        '2026-12-30',
      ),
    ).toBeCloseTo(-10, 6);
  });
});

describe('renderArticleBody', () => {
  // Shape taken from a real stored draft (NVDA:2026-12-17, en).
  const draft = [
    '**LEAD**  ',
    'NVIDIA posted an 11.75 % gain.',
    '',
    '---',
    '',
    '### CONTEXT  ',
    '- **Instrument**: NVIDIA Corp. (NVDA)  ',
    '- **Type**: Stock',
    '',
    '1. First',
    '2. Second'
  ].join('\n');

  it('converts bold, headings, rules and lists instead of showing them literally', () => {
    const html = renderArticleBody(draft);

    expect(html).toContain('<strong>LEAD</strong>');
    expect(html).toContain('<h3>CONTEXT</h3>');
    expect(html).toContain('<hr>');
    expect(html).toContain('<ul><li><strong>Instrument</strong>: NVIDIA Corp. (NVDA)<br></li>');
    expect(html).toContain('<ol><li>First</li><li>Second</li></ol>');
    expect(html).not.toContain('**');
    expect(html).not.toContain('###');
  });

  it('escapes markup the model might have invented', () => {
    const html = renderArticleBody('<img src=x onerror=alert(1)>\n**safe**');

    expect(html).not.toContain('<img');
    expect(html).toContain('&lt;img src=x onerror=alert(1)&gt;');
    expect(html).toContain('<strong>safe</strong>');
  });

  it('returns nothing for an empty body', () => {
    expect(renderArticleBody('')).toBe('');
  });
});

describe('run helpers', () => {
  it('counts the errors JSONB holds', () => {
    expect(runErrorCount(runFixture({ errors: '["a","b"]' }))).toBe(2);
    expect(runErrorCount(runFixture({ errors: '[]' }))).toBe(0);
    expect(runErrorCount(runFixture({ errors: 'not json' }))).toBe(0);
  });

  it('reports a running run as unfinished', () => {
    const run = runFixture({ startedAt: '2026-12-18T06:00:00Z', finishedAt: null });
    expect(runDuration(run)).toBe('—');
    expect(runDuration(runFixture({ startedAt: '2026-12-18T06:00:00Z', finishedAt: '2026-12-18T06:07:00Z' }))).toBe('7m');
  });
});