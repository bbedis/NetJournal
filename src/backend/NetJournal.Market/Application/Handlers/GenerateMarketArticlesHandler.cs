using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Commands;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Shared;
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
    ILogger<GenerateMarketArticlesHandler> logger)
    : ICommandHandler<GenerateMarketArticlesCommand, GenerateMarketArticlesResult>
{
    // Context window fed to the model (spec §6.2).
    private const int WindowDays = 30;

    // Headlines pulled per candidate as narrative context.
    private const int NewsLimit = 5;

    [GeneratedRegex(@"-?\d+(?:[.,]\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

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

        int written = 0, unverified = 0, failures = 0;

        foreach (var candidate in candidates)
        {
            var topicKey = $"{candidate.Instrument.Symbol}:{targetDate:yyyy-MM-dd}";
            var existing = (await articles.GetByTopicAsync(topicKey, ct)).ToList();

            // Fresh headlines per candidate — best-effort narrative context, never required.
            var headlines = SafeHeadlinesAsync(candidate.Instrument, ct);

            foreach (var language in languages)
            {
                ct.ThrowIfCancellationRequested();

                if (existing.Any(a => a.Language == language))
                    continue; // UNIQUE(topic_key, language) — already written, stay idempotent

                try
                {
                    var refs = await headlines;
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
                        NewsRefs: JsonSerializer.Serialize(refs.Select(r => new { r.Title, r.Url }))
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
            "Market articles pass finished: {Candidates} candidates, {Written} drafted, {Unverified} unverified",
            candidates.Count, written, unverified);

        return new GenerateMarketArticlesResult(candidates.Count, written, unverified);
    }

    // ---------- candidate selection ----------

    private sealed record Candidate(
        MarketInstrument Instrument,
        List<MarketQuote> Window,
        MarketQuote Current,
        MarketQuote Previous,
        decimal ChangePct)
    {
        // Commodities and indices lead the run; equities follow (spec §6.1).
        public bool IsPriorityKind => Instrument.Kind is "commodity" or "index";
    }

    private static Candidate? BuildCandidate(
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

    private async Task<List<NetJournal.Shared.Domain.Entities.Article>> SafeHeadlinesAsync(
        MarketInstrument instrument, CancellationToken ct)
    {
        try
        {
            var byName = (await news.SearchByTitleAsync(instrument.Name, NewsLimit, ct)).ToList();
            if (byName.Count == 0 && !string.Equals(instrument.Name, instrument.Symbol, StringComparison.OrdinalIgnoreCase))
                byName = (await news.SearchByTitleAsync(instrument.Symbol, NewsLimit, ct)).ToList();

            return byName;
        }
        catch (Exception ex)
        {
            // Missing headlines narrow the article, they do not stop it.
            logger.LogWarning(ex, "Market articles: headline lookup failed for {Symbol}", instrument.Symbol);
            return [];
        }
    }

    // ---------- context + prompt ----------

    private static string BuildContext(
        Candidate candidate, DateOnly targetDate,
        List<NetJournal.Shared.Domain.Entities.Article> headlines)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"INSTRUMENT: {candidate.Instrument.Name} ({candidate.Instrument.Symbol})");
        sb.AppendLine($"TYPE: {candidate.Instrument.Kind}");
        sb.AppendLine($"DEVISE: {candidate.Instrument.Currency ?? "n/d"}");
        sb.AppendLine($"DATE DE COTATION: {targetDate:yyyy-MM-dd}");
        sb.AppendLine($"PROVENANCE: NetJournal market_quote (donnée de clôture quotidienne)");
        sb.AppendLine();
        sb.AppendLine("HISTORIQUE (30 jours, date=clôture):");
        foreach (var q in candidate.Window)
            sb.AppendLine($"  {q.QuoteDate:yyyy-MM-dd} = {Fmt(q.Close)} {q.Currency ?? candidate.Instrument.Currency ?? ""}".TrimEnd());
        sb.AppendLine();
        sb.AppendLine($"VARIATION OBSERVÉE: {Fmt(candidate.ChangePct)} % entre {candidate.Previous.QuoteDate:yyyy-MM-dd} et {targetDate:yyyy-MM-dd}");

        if (headlines.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("TITRES D'ACTUALITÉ NETJOURNAL (contexte uniquement — ne pas en inférer de cause):");
            foreach (var h in headlines)
                sb.AppendLine($"  - {h.Title}{(h.PublishedAt is null ? "" : $" ({h.PublishedAt:yyyy-MM-dd})")}");
        }

        return sb.ToString();
    }

    // The fixed skeleton mirrors the benchmark in spec §6.1: a dated, taggable, figure-first
    // piece whose every number carries a unit and a window, and whose forward-looking section
    // is phrased as questions because we hold no forecast model.
    private static string BuildPrompt(string language, Candidate candidate, DateOnly targetDate, string context)
        => language.ToLowerInvariant() switch
        {
            "fr" => FrPrompt(candidate, targetDate, context),
            _ => EnPrompt(candidate, targetDate, context)
        };

    private static string FrPrompt(Candidate candidate, DateOnly targetDate, string context) => $"""
        ## Rôle
        Tu es journaliste financière professionnelle. Tu rédiges une note de marché quotidienne.

        ## Règles strictes — non négociables
        - N'utilise QUE les chiffres et les titres fournis dans le BLOC CONTEXTE ci-dessous.
        - N'invente aucun chiffre, aucune date, aucun événement, aucune source, aucune prévision.
        - Chaque chiffre cité porte son unité ET la période à laquelle il se rapporte.
        - Une information manquante s'écrit comme manquante. Ne combles jamais un trou.
        - Les titres d'actualité sont un contexte : n'y infère aucune causalité non mesurée.
        - Aucune projection, aucun objectif de cours, aucune recommandation.

        ## Structure attendue — sections dans cet ordre
        TITRE: titre factuel, sobre, sans chiffre inventé
        CHAPEAU: une phrase qui ouvre sur le mouvement principal
        CE QUI A BOUGÉ: la variation observée, la clôture, la fenêtre de comparaison
        CONTEXTE: uniquement les éléments du bloc CONTEXTE
        À SURVEILLER: points ouverts, formulés en questions — jamais en prévisions
        LIMITES ET SOURCES: ce que ces données ne montrent pas ; source = cotations collectées automatiquement

        Termine par exactement cette phrase :
        « Note rédigée par un modèle de langage à partir de cotations de marché collectées automatiquement, soumise à relecture humaine. Ceci n'est pas un conseil en investissement. »

        ## Longueur
        600 à 1200 mots. Densité avant longueur : aucune remplissure.

        ## Bloc CONTEXTE
        <contexte>
        {context}
        </contexte>
        """;

    private static string EnPrompt(Candidate candidate, DateOnly targetDate, string context) => $"""
        ## Role
        You are a professional financial journalist writing a daily market note.

        ## Strict rules — not negotiable
        - Use ONLY the figures and headlines in the CONTEXT BLOCK below.
        - Invent no figure, no date, no event, no source, no forecast.
        - Every figure you cite carries its unit AND the period it covers.
        - State missing information as missing. Never fill a gap.
        - Headlines are context: infer no causation that the data does not measure.
        - No projection, no price target, no recommendation.

        ## Required structure — sections in this order
        TITLE: a factual, restrained title with no invented figure
        LEAD: one sentence opening on the main move
        WHAT MOVED: the observed change, the close, the comparison window
        CONTEXT: only what the CONTEXT BLOCK contains
        TO WATCH: open questions, phrased as questions — never as forecasts
        LIMITS AND SOURCES: what this data cannot show; source = automatically collected market quotes

        End with exactly this sentence:
        "Note written by a language model from automatically collected market quotes, pending human review. This is not investment advice."

        ## Length
        600 to 1200 words. Density over length: no padding.

        ## CONTEXT BLOCK
        <context>
        {context}
        </context>
        """;

    // ---------- output handling ----------

    // The model is asked for a "TITRE:" marker line; anything else falls back to the first
    // line so a missing marker degrades the title, never the run.
    internal static (string Title, string Body) SplitTitleAndBody(string text)
    {
        var trimmed = text.Trim();
        var newline = trimmed.IndexOf('\n');
        var firstLine = newline < 0 ? trimmed : trimmed[..newline].Trim();
        var rest = newline < 0 ? string.Empty : trimmed[(newline + 1)..].Trim();

        const string marker = "TITRE:";
        if (firstLine.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
        {
            var title = firstLine[marker.Length..].Trim();
            if (title.Length > 0)
                return (title, rest.Length > 0 ? rest : trimmed);
        }

        var fallback = firstLine.Length <= 200 ? firstLine : firstLine[..200];
        return (fallback, rest.Length > 0 ? rest : trimmed);
    }

    /// <summary>
    /// Counted numeric tokens in the body that appear nowhere in the supplied context — the
    /// anti-hallucination review aid (spec §6). A review aid, not a guarantee: unit suffixes
    /// and French decimal commas are normalised before comparison.
    /// </summary>
    internal static int CountUntraceableNumbers(string body, string context)
    {
        var haystack = context.Replace(",", ".");
        var untraceable = new HashSet<string>(StringComparer.Ordinal);

        foreach (Match match in NumberPattern().Matches(body))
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