using System.Text;
using System.Text.Json;
using MassTransit;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared;
using NetJournal.Shared.Exceptions;
using NetJournal.Shared.Infrastructure.News;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Market.Application.Handlers;

/// <summary>
/// The article-writing pipeline (run mode `articles`, daily CronJob, spec §6). One pass:
///   1. select candidates — instruments whose quote on the target date moved at least
///      Market:Articles:MinChangePct (default 2 %) against the previous quote, commodities
///      and indices first;
///   2. gather context from data we already hold — a 30-day quote window plus recent
///      NetJournal headlines matching the instrument name (IArticleQuery, rule I1);
///   3. one LLM pass per (topic, language) — each written in its own language, never
///      translated, so both cite the same figures but read natively;
///   4. post-generation numeric check flags figures not traceable to the supplied context;
///   5. persist status='draft' with full provenance. Nothing publishes automatically.
/// </summary>
public partial class GenerateMarketArticlesHandler(
    IMarketInstrumentRepository instruments,
    IMarketQuoteRepository quotes,
    IMarketArticleRepository articles,
    IArticleQuery news,
    IMarketArticleWriter writer,
    IConfiguration config,
    IPublishEndpoint publisher,
    ILogger<GenerateMarketArticlesHandler> logger,
    INewsSource? externalNews = null)
    : ICommandHandler<GenerateMarketArticlesCommand, GenerateMarketArticlesResult>
{
    // Context window fed to the model (spec §6.2).
    private const int WindowDays = 30;

    // Headlines pulled per candidate as narrative context.
    private const int NewsLimit = 5;

    // How far back the source search reaches around the quote date. A move is explained by
    // news from the last few days, not the whole corpus.
    private const int SourceWindowDays = 3;

    // How much of each source's body reaches the model. A title alone cannot tell it what
    // happened — the title says a record was set, not why or according to whom. A full body
    // would crowd out the quote window, so each source is cut here.
    private const int NewsExcerptChars = 700;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"-?\d+(?:[.,]\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    // The article is HTML: the title is a single <h1>, the sections <h2>–<h6>. Markup must not
    // be counted as prose, so both helpers strip tags before they read a word or a figure.
    [GeneratedRegex(@"<h1[^>]*>(.*?)</h1>",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex HtmlTitle();

    [GeneratedRegex("<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex Tags();

    private static string StripTags(string value) => Tags().Replace(value, string.Empty);

    // The title marker, as models actually write it (T5.4 spike): markdown decoration
    // (**TITRE:** / **TITRE** / ### TITLE), the English "TITLE:" spelling, and the colon
    // all vary. Group 1 = the title when it shares the line with the marker.
    [GeneratedRegex(@"^\s*[*#]*\s*(?:TITRE|TITLE)\s*[*:]*\s*(.*)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex TitleMarker();

    public async Task<GenerateMarketArticlesResult> HandleAsync(
        GenerateMarketArticlesCommand command, CancellationToken ct)
    {
        var languages = (config["Market:Articles:Languages"] ?? "fr,en")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (languages.Length == 0)
            languages = ["fr", "en"];

        var threshold = config.GetValue("Market:Articles:MinChangePct", 2.0m);

        // One history read per instrument, reused for both candidate selection and context.
        var histories = new List<(MarketInstrument Instrument, List<MarketQuote> History)>();
        foreach (var instrument in (await instruments.GetAllAsync(ct)).Where(i => i.Enabled))
        {
            var history = (await quotes.GetByInstrumentAsync(instrument.Id, ct))
                .OrderBy(q => q.QuoteDate)
                .ToList();
            if (history.Count > 0)
                histories.Add((instrument, history));
        }

        if (histories.Count == 0)
        {
            logger.LogInformation("Market articles: no quotes collected yet — nothing to write");
            return new GenerateMarketArticlesResult(0, 0, 0);
        }

        var targetDate = command.TargetDate
            ?? histories.Max(h => h.History[^1].QuoteDate);

        var candidates = histories
            .Select(h => BuildCandidate(h.Instrument, h.History, targetDate, threshold))
            .Where(c => c is not null)
            .Select(c => c!)
            // Commodities and indices first (user's examples: oil, gold), then biggest moves.
            .OrderByDescending(c => c.IsPriorityKind)
            .ThenByDescending(c => Math.Abs(c.ChangePct))
            .ToList();

        if (candidates.Count == 0)
        {
            logger.LogInformation(
                "Market articles: no instrument moved >= {Threshold}% on {Date}", threshold, targetDate);
            return new GenerateMarketArticlesResult(0, 0, 0);
        }

        int written = 0, unverified = 0, failures = 0, skipped = 0;

        foreach (var candidate in candidates)
        {
            var topicKey = $"{candidate.Instrument.Symbol}:{targetDate:yyyy-MM-dd}";
            var existing = (await articles.GetByTopicAsync(topicKey, ct)).ToList();

            // Narrative context is REQUIRED, not best-effort: the quotes alone cannot say WHY a
            // price moved, so a candidate with no collected article is skipped rather than
            // explained from market data alone.
            var refs = await SafeHeadlinesAsync(news, externalNews, candidate.Instrument, targetDate, logger, ct);
            if (refs.Count == 0)
            {
                skipped++;
                logger.LogInformation(
                    "Market article skipped: no collected article explains {TopicKey}", topicKey);
                continue;
            }

            foreach (var language in languages)
            {
                ct.ThrowIfCancellationRequested();

                if (existing.Any(a => a.Language == language))
                    continue; // UNIQUE(topic_key, language) — already written, stay idempotent

                try
                {
                    var context = BuildContext(candidate, targetDate, refs);
                    var text = await writer.WriteAsync(BuildPrompt(language, candidate, targetDate, context), ct);
                    var (title, body) = SplitTitleAndBody(text);

                    var untraceable = CountUntraceableNumbers(body, context);
                    if (untraceable > 0)
                        unverified++;

                    await articles.InsertAsync(new MarketArticle(
                        Id: Guid.NewGuid(),
                        TopicKey: topicKey,
                        Language: language,
                        Title: title,
                        Body: body,
                        Status: "draft",
                        Model: writer.Model,
                        Instruments: JsonSerializer.Serialize(new[]
                        {
                            new { symbol = candidate.Instrument.Symbol, name = candidate.Instrument.Name }
                        }),
                        NewsRefs: JsonSerializer.Serialize(refs.Select(r => new { title = r.Title, url = r.Url }))
                    ), ct);

                    written++;
                    logger.LogInformation(
                        "Market article drafted: {TopicKey} [{Language}] ({Untraceable} untraceable figure(s))",
                        topicKey, language, untraceable);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // One bad topic/language must not abort the rest of the pass.
                    failures++;
                    logger.LogError(ex, "Market article failed: {TopicKey} [{Language}]", topicKey, language);
                }
            }
        }

        if (written == 0 && failures > 0)
            throw new InvalidOperationException(
                $"Market articles: all {failures} generation attempt(s) failed — nothing written");

        logger.LogInformation(
            "Market articles pass finished: {Candidates} candidates, {Written} drafted, " +
            "{Skipped} skipped for lack of sources, {Unverified} unverified",
            candidates.Count, written, skipped, unverified);

        // Drafts are on disk, so open consoles can be told there is something new to review.
        await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Articles, ct);

        return new GenerateMarketArticlesResult(candidates.Count, written, unverified);
    }

    // ---------- candidate selection ----------

    internal sealed record Candidate(
        MarketInstrument Instrument,
        List<MarketQuote> Window,
        MarketQuote Current,
        MarketQuote Previous,
        decimal ChangePct)
    {
        // Commodities and indices lead the run; equities follow (spec §6.1).
        public bool IsPriorityKind => Instrument.Kind is "commodity" or "index";
    }

    internal static Candidate? BuildCandidate(
        MarketInstrument instrument, List<MarketQuote> history, DateOnly targetDate, decimal threshold)
    {
        var current = history.LastOrDefault(q => q.QuoteDate == targetDate);
        if (current is null)
            return null;

        var previous = history.LastOrDefault(q => q.QuoteDate < targetDate);
        if (previous is null || previous.Close == 0m)
            return null; // no baseline: a move cannot be computed, so nothing is claimed

        var changePct = (current.Close - previous.Close) / previous.Close * 100m;
        if (Math.Abs(changePct) < threshold)
            return null;

        var window = history
            .Where(q => q.QuoteDate > targetDate.AddDays(-WindowDays) && q.QuoteDate <= targetDate)
            .ToList();

        return new Candidate(instrument, window, current, previous, changePct);
    }

    internal static async Task<List<NetJournal.Shared.Domain.Entities.Article>> SafeHeadlinesAsync(
        IArticleQuery news,
        INewsSource? external,
        MarketInstrument instrument,
        DateOnly targetDate,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            var since = targetDate
                .AddDays(-SourceWindowDays)
                .ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

            // Distinctive word first ("Apple Inc." -> "Apple"), then the symbol: headlines carry
            // the trading name, the symbol is the fallback when the name matched nothing.
            var terms = new[] { HeadlineToken(instrument.Name), instrument.Symbol }
                .Distinct(StringComparer.OrdinalIgnoreCase);

            List<NetJournal.Shared.Domain.Entities.Article> byName = [];
            foreach (var term in terms)
            {
                byName = (await news.SearchByTitleAsync(term, NewsLimit, ct, since)).ToList();
                if (byName.Count > 0)
                    break;
            }

            // Local corpus explained nothing — widen to the external provider before giving up.
            if (byName.Count == 0 && external is not null)
                byName = (await external.SearchAsync(terms.First(), since, NewsLimit, ct)).ToList();

            return byName;
        }
        catch (Exception ex)
        {
            // An empty result means "no sources", which the caller treats as a skip — a failed
            // lookup must not let an article be written without its context.
            logger.LogWarning(ex, "Market articles: headline lookup failed for {Symbol}", instrument.Symbol);
            return [];
        }
    }

    /// <summary>
    /// The distinctive word of an instrument name: "Apple Inc." → "Apple". Headlines carry the
    /// trading name and never the legal suffix, so the full name matched no row at all. The token
    /// is a prefix of the name, so it can only find a superset of what the name ever could —
    /// which is why the full-name lookup it replaces is gone rather than kept as a fallback.
    /// </summary>
    internal static string HeadlineToken(string name)
    {
        var trimmed = name.Trim();
        var space = trimmed.IndexOf(' ');
        return space < 0 ? trimmed : trimmed[..space];
    }

    // ---------- context + prompt ----------

    internal static string BuildContext(
        Candidate candidate, DateOnly targetDate,
        List<NetJournal.Shared.Domain.Entities.Article> headlines)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"INSTRUMENT: {candidate.Instrument.Name} ({candidate.Instrument.Symbol})");
        sb.AppendLine($"TYPE: {candidate.Instrument.Kind}");
        sb.AppendLine($"DEVISE: {candidate.Instrument.Currency ?? "n/d"}");
        sb.AppendLine($"DATE DE COTATION: {targetDate:yyyy-MM-dd}");
        sb.AppendLine("PROVENANCE: cotations NetJournal market_quote (clôture quotidienne) " +
                      "+ les SOURCES NETJOURNAL listées ci-dessous");
        sb.AppendLine();
        sb.AppendLine("HISTORIQUE (30 jours, date=clôture):");
        foreach (var q in candidate.Window)
            sb.AppendLine($"  {q.QuoteDate:yyyy-MM-dd} = {Fmt(q.Close)} {q.Currency ?? candidate.Instrument.Currency ?? ""}".TrimEnd());
        sb.AppendLine();
        sb.AppendLine($"VARIATION OBSERVÉE: {Fmt(candidate.ChangePct)} % entre {candidate.Previous.QuoteDate:yyyy-MM-dd} et {targetDate:yyyy-MM-dd}");

        if (headlines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("SOURCES NETJOURNAL (titre, date, extrait du corps — à citer, jamais à inventer):");
            foreach (var h in headlines)
            {
                var when = h.PublishedAt is null ? string.Empty : $" ({h.PublishedAt:yyyy-MM-dd})";
                sb.AppendLine($"  - {h.Title}{when}");

                var excerpt = Excerpt(h.Content);
                if (excerpt.Length > 0)
                    sb.AppendLine($"    {excerpt}");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// One whitespace-free line of a source's body, cut at <see cref="NewsExcerptChars"/>.
    /// Markup is stripped first: the corpus holds scraped pages, and tags would spend the
    /// model's attention on nothing.
    /// </summary>
    internal static string Excerpt(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
            return string.Empty;

        var text = Whitespace().Replace(StripTags(content), " ").Trim();
        return text.Length <= NewsExcerptChars ? text : string.Concat(text[..NewsExcerptChars], "…");
    }

    // The fixed skeleton mirrors the benchmark in spec §6.1: a dated, taggable, figure-first
    // piece whose every number carries a unit and a window, and whose forward-looking section
    // is phrased as questions because we hold no forecast model.
    internal static string BuildPrompt(string language, Candidate candidate, DateOnly targetDate, string context)
        => language.ToLowerInvariant() switch
        {
            "fr" => FrPrompt(candidate, targetDate, context),
            _ => EnPrompt(candidate, targetDate, context)
        };

    private static string FrPrompt(Candidate candidate, DateOnly targetDate, string context) => $"""
        ## Rôle
        Tu es analyste en recherche économique. Tu rédiges une note de marché quotidienne
        destinée à une publication HTML.

        ## Règles strictes — non négociables
        - N'utilise QUE les chiffres, les titres et les extraits fournis dans le BLOC CONTEXTE ci-dessous.
        - N'invente aucun chiffre, aucune date, aucun événement, aucune source, aucune prévision.
        - Chaque chiffre cité porte son unité ET la période à laquelle il se rapporte.
        - Une information manquante s'écrit comme manquante. Ne combles jamais un trou.
        - Une cause ne s'affirme que si une SOURCE du bloc CONTEXTE l'énonce ; elle porte alors
          le nom de cette source. Sans source, aucune causalité : écris que le mouvement reste
          inexpliqué par les données fournies, plutôt que de l'attribuer.
        - Aucune projection, aucun objectif de cours, aucune recommandation.

        ## Format de sortie — HTML uniquement
        - Réponds UNIQUEMENT par un fragment HTML : ni <html>, ni <head>, ni <body>,
          ni ```html, ni texte autour. Le fragment commence par <h1>.
        - Le titre de la note est un seul <h1>, factuel et sobre, sans chiffre inventé.
        - Les sections principales sont des <h2>, dans l'ordre ci-dessous ; les
          sous-sections éventuelles utilisent <h3> à <h6>, sans en sauter de niveau.
        - Le CHAPEAU est un <p> immédiatement après le <h1>.
        - Paragraphes en <p>, énumérations en <ul> ou <ol>, emphase en <strong>.
        - N'écris jamais de markdown (**, ###, -) : le corps est du HTML, pas du texte.

        ## Structure attendue — sections dans cet ordre
        <h1> titre factuel, sobre, sans chiffre inventé
        <p> CHAPEAU : une phrase qui ouvre sur le mouvement principal et, lorsqu'une source
             l'indique, ce qui le pilote
        <h2> Ce qui a bougé — la variation observée, la clôture, la fenêtre de comparaison
        <h2> Ce qui l'explique — le pourquoi de ce mouvement : ce que les SOURCES rapportent
             de cet actif, de son marché ou de son secteur, chaque explication nommant sa
             source ; si aucune source n'explique le mouvement, dis-le explicitement
        <h2> Contexte — uniquement les éléments du bloc CONTEXTE
        <h2> À surveiller — points ouverts, formulés en questions, jamais en prévisions
        <h2> Limites et sources — ce que ces données ne montrent pas ;
             sources = cotations collectées automatiquement et les SOURCES NETJOURNAL du bloc

        Termine par exactement cette phrase, dans un <p> :
        « Note rédigée par un modèle de langage à partir de cotations de marché collectées automatiquement, soumise à relecture humaine. Ceci n'est pas un conseil en investissement. »

        ## Longueur
        600 à 1200 mots. Densité avant longueur : aucune remplissure. Un <h2> par section,
        plusieurs paragraphes par section lorsque le contexte le permet.

        ## Bloc CONTEXTE
        <contexte>
        {context}
        </contexte>
        """;

    private static string EnPrompt(Candidate candidate, DateOnly targetDate, string context) => $"""
        ## Role
        You are an economic research analyst writing a daily market note for HTML publication.

        ## Strict rules — not negotiable
        - Use ONLY the figures, headlines and excerpts in the CONTEXT BLOCK below.
        - Invent no figure, no date, no event, no source, no forecast.
        - Every figure you cite carries its unit AND the period it covers.
        - State missing information as missing. Never fill a gap.
        - A cause may be stated only when a SOURCE in the CONTEXT BLOCK states it, and then
          carries that source's name. With no source, no causation: write that the move stays
          unexplained by the data given, rather than attributing it.
        - No projection, no price target, no recommendation.

        ## Output format — HTML only
        - Answer with an HTML fragment ONLY: no <html>, no <head>, no <body>,
          no ```html fence, no prose around it. The fragment starts with <h1>.
        - The note title is a single <h1>, factual and restrained, with no invented figure.
        - Main sections are <h2>, in the order below; any subsections use <h3> to <h6>
          without skipping a level.
        - The LEAD is a <p> immediately after the <h1>.
        - Paragraphs as <p>, lists as <ul> or <ol>, emphasis as <strong>.
        - Never write markdown (**, ###, -): the body is HTML, not text.

        ## Required structure — sections in this order
        <h1> a factual, restrained title with no invented figure
        <p> LEAD: one sentence opening on the main move and, where a source gives one, what
             drives it
        <h2> What moved — the observed change, the close, the comparison window
        <h2> What explains it — the why of this move: what the SOURCES report about this
             instrument, its market or its sector, each explanation naming its source; if no
             source explains the move, say so explicitly
        <h2> Context — only what the CONTEXT BLOCK contains
        <h2> To watch — open questions, phrased as questions, never as forecasts
        <h2> Limits and sources — what this data cannot show;
             sources = automatically collected market quotes and the NetJournal SOURCES block

        End with exactly this sentence, inside a <p>:
        "Note written by a language model from automatically collected market quotes, pending human review. This is not investment advice."

        ## Length
        600 to 1200 words. Density over length: no padding. One <h2> per section,
        several paragraphs per section where the context supports it.

        ## CONTEXT BLOCK
        <context>
        {context}
        </context>
        """;

    // ---------- output handling ----------

    // An HTML article leads with its <h1>: that text is the title, and the element is taken
    // out of the body so the headline is not rendered twice.
    //
    // Below that, the model is asked for a "TITRE:" marker line; decoration, the English
    // "TITLE:" spelling and a missing colon are all tolerated (T5.4 spike). A marker alone
    // on its line means the title is the next non-empty line. Anything else falls back to
    // the first line so a missing marker degrades the title, never the run.
    internal static (string Title, string Body) SplitTitleAndBody(string text)
    {
        var trimmed = text.Trim();

        var heading = HtmlTitle().Match(trimmed);
        if (heading.Success)
        {
            var title = StripTags(heading.Groups[1].Value).Trim();
            if (title.Length > 0)
            {
                var body = HtmlTitle().Replace(trimmed, string.Empty).Trim();
                return (title.Length <= 200 ? title : title[..200], body.Length > 0 ? body : trimmed);
            }
        }

        var newline = trimmed.IndexOf('\n');
        var firstLine = newline < 0 ? trimmed : trimmed[..newline].Trim();
        var rest = newline < 0 ? string.Empty : trimmed[(newline + 1)..].Trim();

        var match = TitleMarker().Match(firstLine);
        if (match.Success)
        {
            var inline = match.Groups[1].Value.Trim();
            if (inline.Length > 0)
                return (inline, rest.Length > 0 ? rest : trimmed);

            // Marker alone on its line: the title is the next non-empty line.
            var lines = rest.Split('\n');
            var titleIndex = Array.FindIndex(lines, l => l.Trim().Length > 0);
            if (titleIndex >= 0)
            {
                var title = lines[titleIndex].Trim();
                var body = string.Join('\n', lines[(titleIndex + 1)..]).Trim();
                return (title, body.Length > 0 ? body : trimmed);
            }
        }

        var fallback = firstLine.Length <= 200 ? firstLine : firstLine[..200];
        return (fallback, rest.Length > 0 ? rest : trimmed);
    }

    /// <summary>
    /// Counted numeric tokens in the body that appear nowhere in the supplied context — the
    /// anti-hallucination review aid (spec §6). A review aid, not a guarantee: unit suffixes
    /// and French decimal commas are normalised before comparison. Tags are stripped first, so
    /// a figure inside markup is never read as a claim.
    /// </summary>
    internal static int CountUntraceableNumbers(string body, string context)
    {
        var haystack = context.Replace(",", ".");
        var untraceable = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in NumberPattern().Matches(StripTags(body)))
        {
            var token = match.Value;
            var normalised = token.Replace(",", ".");
            if (haystack.Contains(normalised, StringComparison.Ordinal))
                continue;
            // Also accept the un-normalised spelling, so "1,5" matches a context written "1,5".
            if (context.Contains(token, StringComparison.Ordinal))
                continue;
            untraceable.Add(normalised);
        }

        return untraceable.Count;
    }

    // Invariant decimal rendering: the same digits reach the model in every locale.
    private static string Fmt(decimal value)
        => value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// Queues one rewrite (admin "Regenerate" button) and answers immediately. The pass itself —
/// a full LLM call — runs in <see cref="MarketArticleRegenerator"/>; the request would otherwise
/// hang for as long as the model takes. Drafts only: a published article is content, not a work
/// in progress.
/// </summary>
public class RegenerateArticleCommandHandler(
    IMarketArticleRepository articles,
    IMarketArticleRegenerator regenerator)
    : ICommandHandler<RegenerateArticleCommand, MarketArticle?>
{
    // A marker older than this is a crashed process, not a running job. Without the escape a
    // restart would leave the row marked and the console unable to rewrite it, ever.
    private const int StaleMinutes = 15;

    public async Task<MarketArticle?> HandleAsync(RegenerateArticleCommand command, CancellationToken ct)
    {
        var article = await articles.GetByIdAsync(command.Id, ct)
            ?? throw new NotFoundException($"Article {command.Id} not found.");
        if (article.Status != "draft")
            throw new BadRequestException(
                $"Article {command.Id} is '{article.Status}'; only drafts can be regenerated.");
        if (article.RegeneratingAt is { } started && started > DateTime.UtcNow.AddMinutes(-StaleMinutes))
            throw new BadRequestException($"Article {command.Id} is already being regenerated.");

        var startedAt = DateTime.UtcNow;
        await articles.SetRegeneratingAsync(command.Id, startedAt, ct);
        regenerator.Start(article with { RegeneratingAt = startedAt });

        return article with { RegeneratingAt = startedAt };
    }

    // Topic keys are written by the daily pass as "{symbol}:{quote_date:yyyy-MM-dd}".
    internal static (string Symbol, DateOnly Date) SplitTopicKey(string topicKey)
    {
        var parts = topicKey.Split(':', 2);
        if (parts.Length != 2 ||
            !DateOnly.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date))
        {
            throw new BadRequestException($"'{topicKey}' is not a SYMBOL:DATE topic key.");
        }

        return (parts[0], date);
    }
}

/// <summary>
/// Runs the rewrite off the request. Every dependency is a singleton, so the task holds them
/// directly — no scope to open, and nothing is kept in memory that the row does not also record:
/// <c>regenerating_at</c> is the durable evidence that a pass is in flight.
/// </summary>
public sealed class MarketArticleRegenerator(
    IMarketInstrumentRepository instruments,
    IMarketQuoteRepository quotes,
    IMarketArticleRepository articles,
    IArticleQuery news,
    IMarketArticleWriter writer,
    IPublishEndpoint publisher,
    ILogger<MarketArticleRegenerator> logger,
    INewsSource? externalNews = null) : IMarketArticleRegenerator
{
    /// <summary>Fire-and-forget. Never throws: a failed rewrite is logged and the row unmarked.</summary>
    public void Start(MarketArticle article) => _ = Task.Run(() => RunAsync(article));

    private async Task RunAsync(MarketArticle article)
    {
        var ct = CancellationToken.None;

        try
        {
            var (symbol, date) = RegenerateArticleCommandHandler.SplitTopicKey(article.TopicKey);

            var instrument = (await instruments.GetAllAsync(ct))
                .FirstOrDefault(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
            if (instrument is null)
            {
                logger.LogWarning(
                    "Market article regeneration skipped: no instrument matches '{Symbol}'", symbol);
                return;
            }

            var history = (await quotes.GetByInstrumentAsync(instrument.Id, ct))
                .OrderBy(q => q.QuoteDate).ToList();

            // 0 disables the movement gate: the article exists, so it qualified when it was
            // written. What is re-read is the context, not the decision to write about it.
            var candidate = GenerateMarketArticlesHandler.BuildCandidate(instrument, history, date, 0m);
            if (candidate is null)
            {
                logger.LogWarning(
                    "Market article regeneration skipped: no quote pair for {Symbol} around {Date}",
                    symbol, date);
                return;
            }

            // Same rule as the scheduled pass: a rewrite needs the collected articles that
            // explain the move, not the quotes on their own.
            var headlines = await GenerateMarketArticlesHandler.SafeHeadlinesAsync(
                news, externalNews, instrument, date, logger, ct);
            if (headlines.Count == 0)
            {
                logger.LogWarning(
                    "Market article regeneration skipped: no collected article explains {TopicKey} — " +
                    "refusing to rewrite from market data alone", article.TopicKey);
                // The row is untouched, but the console still needs to hear about it so it can
                // drop the "regenerating" state — the rewrite was canceled, not performed.
                await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Regenerated, ct);
                return;
            }

            var context = GenerateMarketArticlesHandler.BuildContext(candidate, date, headlines);

            var text = await writer.WriteAsync(
                GenerateMarketArticlesHandler.BuildPrompt(article.Language, candidate, date, context), ct);
            var (title, body) = GenerateMarketArticlesHandler.SplitTitleAndBody(text);

            // Provenance is rewritten with the content: the sources and the market window that
            // produced THIS text, not the ones that produced the text being replaced.
            await articles.SetRegeneratedAsync(
                article.Id, title, body, writer.Model,
                JsonSerializer.Serialize(new[]
                {
                    new { symbol = instrument.Symbol, name = instrument.Name }
                }),
                JsonSerializer.Serialize(headlines.Select(r => new { title = r.Title, url = r.Url })),
                ct);

            await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Regenerated, ct);

            logger.LogInformation(
                "Market article regenerated: {TopicKey} [{Language}] ({Untraceable} untraceable figure(s))",
                article.TopicKey, article.Language,
                GenerateMarketArticlesHandler.CountUntraceableNumbers(body, context));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Market article regeneration failed: {TopicKey} [{Language}]",
                article.TopicKey, article.Language);
        }
        finally
        {
            // Always clear the marker. A row left marked is a row the console can never rewrite.
            try
            {
                await articles.SetRegeneratingAsync(article.Id, null, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Market article regeneration could not clear its marker: {Id}",
                    article.Id);
            }
        }
    }
}
