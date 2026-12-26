using System.ClientModel;
using Microsoft.Extensions.Configuration;
using OpenAI;
using OpenAI.Chat;
using NetJournal.Market.Application.Articles;
using Serilog;

namespace NetJournal.Market.Infrastructure.Llm;

/// <summary>
/// The Market service's LLM boundary (rule I1: the OpenAI SDK is confined to this file).
/// Same stack and same config keys as the Annotator — LM Studio by default
/// (OpenAI-compatible, <c>http://localhost:1234/v1</c>, model <c>gpt-oss-20b</c>), every
/// deploy overriding <c>Llm:Endpoint</c> / <c>Llm:Model</c> / <c>Llm:ApiKey</c>.
/// Text mode only: gpt-oss rejects <c>response_format</c>, so the article shape is enforced
/// by the prompt.
/// </summary>
public class LlmArticleWriter : IMarketArticleWriter
{
    private readonly ChatClient _chatClient;
    private readonly int _maxAttempts;
    private readonly int _retryDelayMs;

    public LlmArticleWriter(IConfiguration config)
    {
        Model = config["Llm:Model"] ?? "gpt-oss-20b";
        var apiKey = config["Llm:ApiKey"] ?? "none";
        var options = new OpenAIClientOptions { Endpoint = new Uri(config["Llm:Endpoint"] ?? "http://localhost:1234/v1") };

        _chatClient = new OpenAIClient(new ApiKeyCredential(apiKey), options).GetChatClient(Model);
        _maxAttempts = ReadPositiveInt(config["Llm:MaxAttempts"], 3);
        _retryDelayMs = ReadPositiveInt(config["Llm:RetryDelayMs"], 1500);
    }

    public string Model { get; }

    public async Task<string> WriteAsync(string prompt, CancellationToken ct = default)
    {
        var messages = new ChatMessage[] { new UserChatMessage(prompt) };
        var options = new ChatCompletionOptions
        {
            Temperature = 0.4f, // some latitude in prose, none in the figures we hand it
            MaxOutputTokenCount = 4000
        };

        var lastError = "no attempt ran";
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var response = await _chatClient.CompleteChatAsync(messages, options, ct);
                var text = response?.Value?.Content is { Count: > 0 } content ? content[0].Text : null;

                if (!string.IsNullOrWhiteSpace(text))
                    return text.Trim();

                lastError = $"empty LLM content (attempt {attempt}/{_maxAttempts})";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = $"{ex.GetType().Name} (attempt {attempt}/{_maxAttempts}): {ex.Message}";
            }

            if (attempt < _maxAttempts)
                await Task.Delay(_retryDelayMs, ct);
        }

        // A silently empty article is worse than a failed run: the admin app would have
        // nothing to review and the CronJob would look green.
        var error = new LlmArticleException(
            $"Market article generation failed after {_maxAttempts} attempt(s); prompt_len={prompt.Length} — last: {lastError}");
        Log.Warning(error.Message);
        throw error;
    }

    private static int ReadPositiveInt(string? raw, int fallback)
        => int.TryParse(raw, out var value) && value > 0 ? value : fallback;
}

/// <summary>Raised when every LLM attempt produced no usable article text.</summary>
public class LlmArticleException(string message) : Exception(message);