import { MarketQuote, MarketRun } from './market-api.service';

// Display helpers shared by the dashboard's last-run panel and the runs table.

/**
 * The move a topic is about: the close on `sessionDate` against the close of the session
 * before it, in per-cent, signed. Null when either close is missing — a move that cannot be
 * computed is not a move of zero, and the queue must not read it as a quiet day.
 *
 * The figure is what made an article newsworthy, so it belongs next to the title: without it
 * a reviewer cannot see that a note is about a 9913 % jump that is really a pence-vs-pound
 * unit mismatch in the stored series.
 */
export function sessionMovePct(quotes: MarketQuote[], sessionDate: string): number | null {
  const ordered = [...quotes].sort((a, b) => a.quoteDate.localeCompare(b.quoteDate));
  const onDate = ordered.filter((q) => q.quoteDate === sessionDate);
  const before = ordered.filter((q) => q.quoteDate < sessionDate);
  const current = onDate[onDate.length - 1];
  const previous = before[before.length - 1];

  if (!current || !previous || previous.close === 0) return null;
  return ((current.close - previous.close) / previous.close) * 100;
}

export function runErrorCount(run: MarketRun): number {
  try {
    const parsed = JSON.parse(run.errors);
    return Array.isArray(parsed) ? parsed.length : 0;
  } catch {
    return 0;
  }
}

export function runDuration(run: MarketRun): string {
  if (!run.finishedAt) return '—';
  const mins = Math.round(
    (new Date(run.finishedAt).getTime() - new Date(run.startedAt).getTime()) / 60000
  );
  return `${mins}m`;
}

export function runStatusClass(status: string): string {
  if (status === 'succeeded') return 'badge-success';
  if (status === 'partial') return 'badge-warning';
  if (status === 'failed') return 'badge-danger';
  return 'badge-info';
}

export function articleStatusClass(status: string): string {
  if (status === 'published') return 'badge-success';
  if (status === 'draft') return 'badge-warning';
  if (status === 'rejected') return 'badge-danger';
  return 'badge-neutral';
}

const escapeHtml = (value: string) =>
  value
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;');

const inline = (value: string) => value.replace(/\*\*([^*\n]+)\*\*/g, '<strong>$1</strong>');

/**
 * Turn a drafted article body into safe HTML.
 *
 * Bodies are markdown, not HTML — verified against the running API: every stored body uses
 * **bold**, ### headings, --- rules, "- " bullets and "1. " numbers, and none contains a tag.
 * The generation prompts (GenerateMarketArticlesHandler FrPrompt/EnPrompt) ask for plain text
 * with **bold** section labels; the model adds the rest on its own. Feeding that text straight
 * to [innerHTML] is what made the asterisks show and the line breaks collapse.
 *
 * Everything is escaped first, so nothing the model produced can execute — the prose arrives
 * from external feeds, which makes it untrusted. Only the constructs above are then applied.
 */
export function renderArticleBody(body: string): string {
  if (!body) return '';

  const out: string[] = [];
  let paragraph: string[] = [];
  let list: { ordered: boolean; items: string[] } | null = null;

  const flushParagraph = () => {
    if (paragraph.length) out.push(`<p>${paragraph.join('')}</p>`);
    paragraph = [];
  };
  const flushList = () => {
    if (!list) return;
    const tag = list.ordered ? 'ol' : 'ul';
    out.push(`<${tag}>${list.items.map(item => `<li>${item}</li>`).join('')}</${tag}>`);
    list = null;
  };

  for (const source of body.replace(/\r\n/g, '\n').split('\n')) {
    // Two trailing spaces are markdown's hard line break, so test before trimming.
    const hard = / {2}$/.test(source) ? '<br>' : '';
    const line = escapeHtml(source.trim());

    if (!line) {
      flushParagraph();
      flushList();
      continue;
    }
    if (/^-{3,}$/.test(line)) {
      flushParagraph();
      flushList();
      out.push('<hr>');
      continue;
    }

    const heading = /^(#{1,3})\s+(.*)$/.exec(line);
    if (heading) {
      flushParagraph();
      flushList();
      const level = heading[1].length;
      out.push(`<h${level}>${inline(heading[2])}</h${level}>`);
      continue;
    }

    const bullet = /^[-*]\s+(.*)$/.exec(line);
    const numbered = /^\d+\.\s+(.*)$/.exec(line);
    if (bullet || numbered) {
      flushParagraph();
      const ordered = Boolean(numbered);
      if (!list || list.ordered !== ordered) {
        flushList();
        list = { ordered, items: [] };
      }
      list.items.push(`${inline(bullet?.[1] ?? numbered?.[1] ?? '')}${hard}`);
      continue;
    }

    flushList();
    paragraph.push(`${inline(line)}${hard || ' '}`);
  }
  flushParagraph();
  flushList();

  return out.join('');
}