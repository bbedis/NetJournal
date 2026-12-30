using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using NetJournal.Market.Application;
using NetJournal.Market.Application.Articles;
using NetJournal.Market.Application.Handlers;
using NetJournal.Market.Domain.Abstractions;
using NetJournal.Market.Domain.Entities;
using NetJournal.Market.Domain.Messages;
using NetJournal.Shared.Infrastructure.News;
using NetJournal.Shared.Infrastructure.Repositories;

namespace NetJournal.Market.Articles.Infrastructure.Messaging;

/// <summary>
/// The article-writing consumer — the market half of the annotation shape: the scheduled pass
/// and the admin console both publish a <see cref="MarketArticleRequested"/> and this consumes
/// it, so neither holds an LLM call open. One message is one (topic, language), which is exactly
/// one LLM pass and one row.
/// <para>
/// A null <c>ArticleId</c> is a fresh draft (insert, status draft); a set one is the console's
/// rewrite of an existing draft (update in place, then clear the in-flight marker). The work up
/// to the LLM pass is the same for both, so it is written once here rather than duplicated.
/// </para>
/// <para>
/// Every guard the in-process version had is kept: the movement gate (relaxed to 0 on a rewrite,
/// because the article already qualified when it was written), the requirement that collected
/// headlines explain the move, and the numeric traceability count recorded as a review aid.
/// </para>
/// </summary>
public class MarketArticleConsumer(
    IMarketInstrumentRepository instruments,
    IMarketQuoteRepository quotes,
    IMarketArticleRepository articles,
    IArticleQuery news,
    IMarketArticleWriter writer,
    IConfiguration config,
    IPublishEndpoint publisher,
    ILogger<MarketArticleConsumer> logger,
    INewsSource? externalNews = null) : IConsumer<MarketArticleRequested>
{
    public async Task Consume(ConsumeContext<MarketArticleRequested> context)
    {
        var message = context.Message;
        var ct = context.CancellationToken;
        var (symbol, date) = RegenerateArticleCommandHandler.SplitTopicKey(message.TopicKey);

        var instrument = (await instruments.GetAllAsync(ct))
            .FirstOrDefault(i => string.Equals(i.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
        if (instrument is null)
        {
            // Nothing to write against, but a rewrite still has to release its marker or the
            // console can never retry this row.
            await AbandonAsync(message, $"no instrument matches '{symbol}'", ct);
            return;
        }

        // 0 disables the movement gate on a rewrite: the article exists, so it qualified when it
        // was written. What is re-read is the context, not the decision to write about it.
        var threshold = message.ArticleId is null
            ? config.GetValue("Market:Articles:MinChangePct", 2.0m)
            : 0m;

        var history = (await quotes.GetByInstrumentAsync(instrument.Id, ct))
            .OrderBy(q => q.QuoteDate).ToList();

        var candidate = GenerateMarketArticlesHandler.BuildCandidate(instrument, history, date, threshold);
        if (candidate is null)
        {
            await AbandonAsync(message, $"no quote pair for {symbol} around {date:yyyy-MM-dd}", ct);
            return;
        }

        // Narrative context is REQUIRED, not best-effort: the quotes alone cannot say WHY a price
        // moved, so a candidate with no collected article is skipped rather than explained from
        // market data alone.
        var refs = await GenerateMarketArticlesHandler.SafeHeadlinesAsync(
            news, externalNews, instrument, date, logger, ct);
        if (refs.Count == 0)
        {
            await AbandonAsync(message, $"no collected article explains {message.TopicKey}", ct);
            return;
        }

        // Built outside the try: the traceability check below reads the same context that reached
        // the model, so it has to outlive the call rather than be rebuilt a second time.
        var promptContext = GenerateMarketArticlesHandler.BuildContext(candidate, date, refs);

        string title, body;
        try
        {
            var text = await writer.WriteAsync(
                GenerateMarketArticlesHandler.BuildPrompt(message.Language, candidate, date, promptContext), ct);
            (title, body) = GenerateMarketArticlesHandler.SplitTitleAndBody(text);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One bad topic/language must not take the consumer down, and a rewrite must not
            // leave its row marked as in flight.
            await AbandonAsync(message, $"writing failed: {ex.Message}", ct);
            return;
        }

        var untraceable = GenerateMarketArticlesHandler.CountUntraceableNumbers(body, promptContext);
        var instrumentsJson = JsonSerializer.Serialize(new[]
        {
            new { symbol = instrument.Symbol, name = instrument.Name }
        });
        var refsJson = JsonSerializer.Serialize(refs.Select(r => new { title = r.Title, url = r.Url }));

        if (message.ArticleId is { } articleId)
        {
            // Provenance is rewritten with the content: the sources and the market window that
            // produced THIS text, not the ones that produced the text being replaced.
            await articles.SetRegeneratedAsync(
                articleId, title, body, writer.Model, instrumentsJson, refsJson, ct);
            await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Regenerated, ct);
            logger.LogInformation(
                "Market article regenerated: {TopicKey} [{Language}] ({Untraceable} untraceable figure(s))",
                message.TopicKey, message.Language, untraceable);
        }
        else
        {
            await articles.InsertAsync(new MarketArticle(
                Id: Guid.NewGuid(),
                TopicKey: message.TopicKey,
                Language: message.Language,
                Title: title,
                Body: body,
                Status: "draft",
                Model: writer.Model,
                Instruments: instrumentsJson,
                NewsRefs: refsJson
            ), ct);
            await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Articles, ct);
            logger.LogInformation(
                "Market article drafted: {TopicKey} [{Language}] ({Untraceable} untraceable figure(s))",
                message.TopicKey, message.Language, untraceable);
        }
    }

    /// <summary>
    /// The row is left untouched but the caller still has to hear about it: a rewrite releases its
    /// marker so the console can drop the spinner, and a skipped draft is simply not written.
    /// </summary>
    private async Task AbandonAsync(MarketArticleRequested message, string reason, CancellationToken ct)
    {
        logger.LogWarning("Market article skipped ({Reason}): {TopicKey} [{Language}]",
            reason, message.TopicKey, message.Language);

        if (message.ArticleId is { } articleId)
        {
            try
            {
                await articles.SetRegeneratingAsync(articleId, null, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Market article could not clear its marker: {Id}", articleId);
            }

            await MarketChanges.NotifyAsync(publisher, logger, MarketChanges.Regenerated, ct);
        }
    }
}