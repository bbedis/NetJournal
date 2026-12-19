import { renderArticleBody, runDuration, runErrorCount } from './market-format';
import { runFixture } from './market-fixtures';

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