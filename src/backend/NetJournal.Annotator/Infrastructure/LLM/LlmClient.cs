using System;
using System.ClientModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using OpenAI;
using OpenAI.Chat;
using NetJournal.Annotator.Application;
using NetJournal.Shared.Domain.Entities;
using Serilog;

namespace NetJournal.Annotator.Infrastructure.LLM;

public class LlmClient : ILlmClient
{
    private readonly ChatClient _chatClient;
    private readonly int _maxAttempts;
    private readonly int _retryDelayMs;

    public LlmClient(IConfiguration config)
    {
        // Defaults point at a local LM Studio (OpenAI-compatible, :1234/v1, gpt-oss-20b).
        // Every deploy overrides these via Llm:Endpoint / Llm:Model / Llm:ApiKey
        // (env vars / netjournal-secrets). Keep the model name in sync with the e2e
        // compose default (gpt-oss-20b) so local runs and E2E-full agree.
        var endpoint = config["Llm:Endpoint"] ?? "http://localhost:1234/v1";
        var model = config["Llm:Model"] ?? "gpt-oss-20b";
        var apiKey = config["Llm:ApiKey"] ?? "lmstudio";

        // Retry the transient empty-output case: a local 20B model on cold start can answer
        // with empty/whitespace content or a truncated JSON before it warms up. Llm:MaxAttempts
        // (default 3) and Llm:RetryDelayMs (default 1500) make the tolerance tunable per deploy.
        _maxAttempts = (int.TryParse(config["Llm:MaxAttempts"], out var ma) && ma > 0) ? ma : 2;
        _retryDelayMs = (int.TryParse(config["Llm:RetryDelayMs"], out var rd) && rd > 0) ? rd : 1500;

        var options = new OpenAIClientOptions { Endpoint = new Uri(endpoint) };
        var openAiClient = new OpenAIClient(new ApiKeyCredential(apiKey), options);
        _chatClient = openAiClient.GetChatClient(model);
    }

    public async Task<EntityMetadata> ExtractAsync(string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            return EntityMetadata.Empty;

        var systemPrompt = """
            ## Rôle
            Tu es un assistant expert en analyse sémantique et extraction de métadonnées pour des articles de presse et de finance.

            ## Tâche
            Analyse le texte ci-dessous et extrais toutes les métadonnées structurées permettant d'indexer, filtrer et retrouver cet article dans une base de connaissances personnelle (type Obsidian).

            ## Format de sortie attendu
            Retourne UNIQUEMENT un objet JSON valide, sans texte additionnel, selon ce schéma :

            {
              "article": {
                "titre": "string ou null",
                "sous_titre": "string ou null",
                "auteur": ["string"] ou null,
                "date_publication": "YYYY-MM-DD ou null",
                "date_evenement": "YYYY-MM-DD ou null",
                "source": "string ou null",
                "url": "string ou null",
                "langue": "string (code ISO 639-1)",
                "type_contenu": "article | analyse | tribune | dépêche | interview",
                "secteur": ["finance", "économie", "politique", "technologie"],
                "mots_cles": ["string"],
                "resume_1_ligne": "string"
              },
              "entites_nommees": {
                "personnes": [
                  {"nom": "string", "fonction": "string ou null", "organisation": "string ou null"}
                ],
                "organisations": [
                  {"nom": "string", "type": "entreprise | institution | ONG | autre", "pays": "string ou null"}
                ],
                "lieux": {
                  "pays": ["string (code ISO 3166-1 alpha-2 si possible)"],
                  "villes": ["string"],
                  "regions": ["string"]
                },
                "evenements": [
                  {"nom": "string", "date": "YYYY-MM-DD ou null", "type": "string"}
                ],
                "instruments_financiers": [
                  {"nom": "string", "type": "action | obligation | devise | crypto | indice", "symbole": "string ou null"}
                ]
              },
              "contexte": {
                "themes_principaux": ["string"],
                "sentiment": "positif | neutre | négatif | mixte",
                "pertinence_temporelle": "actuel | historique | prospectif",
                "niveau_technique": "grand_public | professionnel | expert"
              },
              "indexation": {
                "tags_recherche": ["string"],
                "categorie_metier": ["M&A", "banque", "fintech", "marchés", "régulation"],
                "entites_prioritaires": ["liste des 3-5 entités les plus importantes de l'article"]
              }
            }
            """;

        var messages = new ChatMessage[]
        {
            new SystemChatMessage(systemPrompt),
            new UserChatMessage($"Extract entities from this article content delimited by XML tags:\n<article_content>\n{content}\n</article_content>")
        };

        var options = new ChatCompletionOptions
        {
            Temperature = 0f,
            // Measured 2026-12-24, not guessed: at 1500 the Ollama host hit finish_reason=length
            // and truncated the JSON mid-object (it spends 1759 completion tokens on one article,
            // reasoning included — GPT-OSS cannot disable thinking). 4000 lets it finish at
            // finish_reason=stop. LM Studio used 800 for the same article, so the higher cap
            // costs it nothing — a cap bounds, it does not target.
            MaxOutputTokenCount = 4000
            // Text mode: the gpt-oss-20b backend rejects response_format "json_object"
            // (only "json_schema"/"text" are accepted), so the JSON shape is enforced by
            // the system prompt, not by the API response_format field.
        };

        // Retry the transient empty-output case: a local 20B model on cold start can answer
        // with empty/whitespace content or a truncated/invalid JSON before it warms up. Those
        // empties used to be swallowed into empty metadata (the exact failure mode the e2e
        // LLM-enrichment gate exists to catch). A parsed payload — even with no entities — is a
        // terminal, real answer for that input, so only empty/failed responses are retried.
        RichMetadata? rich = null;
        var lastError = "no attempt ran";
        for (var attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var response = await _chatClient.CompleteChatAsync(messages, options, ct);

                // Text mode: the gpt-oss-20b backend rejects response_format json_object, so the
                // JSON shape is enforced by the prompt. The model may wrap the JSON in markdown
                // fences or pad it with prose — isolate the first balanced top-level object.
                var rawJson = response?.Value?.Content is { Count: > 0 } c ? c[0].Text : null;
                if (string.IsNullOrWhiteSpace(rawJson))
                {
                    lastError = $"empty LLM content (attempt {attempt}/{_maxAttempts})";
                    continue;
                }

                var json = ExtractJsonObject(rawJson) ?? rawJson;
                try
                {
                    rich = JsonSerializer.Deserialize(json, LlmJsonContext.Default.RichMetadata);
                }
                catch (JsonException ex)
                {
                    lastError = $"malformed JSON (attempt {attempt}/{_maxAttempts}): {ex.Message}";
                    rich = null;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Transient transport/endpoint error — retry before giving up.
                lastError = $"{ex.GetType().Name} (attempt {attempt}/{_maxAttempts}): {ex.Message}";
                rich = null;
            }

            // A parsed payload (rich != null) is terminal — break so we don't re-run a real
            // entity-free article. Empty/failed attempts back off and retry.
            if (rich is not null)
                break;

            if (attempt < _maxAttempts)
                await Task.Delay(_retryDelayMs, ct);
        }

        if (rich is null)
        {
            // Every attempt failed (empty/truncated/invalid output or transport error): a
            // silently-degraded LLM. Throw instead of returning hollow metadata so the handler
            // marks the article `failed` (for the retry worker) rather than indexing it empty.
            var err = new LlmExtractionException(
                $"LLM extraction failed after {_maxAttempts} attempt(s); content_len={content.Length} " +
                $"snippet='{content[..Math.Min(120, content.Length)]}' — last: {lastError}");
            Log.Warning(err.Message);
            throw err;
        }

        var companiesList = new List<string>();
        if (rich.EntitesNommees?.Organisations != null)
        {
            foreach (var org in rich.EntitesNommees.Organisations)
            {
                if (!string.IsNullOrWhiteSpace(org.Nom))
                    companiesList.Add(org.Nom.Trim());
            }
        }
        if (!string.IsNullOrWhiteSpace(rich.Article?.Source))
        {
            var sources = rich.Article.Source.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            companiesList.AddRange(sources);
        }
        var companies = companiesList.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var personsList = new List<string>();
        if (rich.EntitesNommees?.Personnes != null)
        {
            foreach (var p in rich.EntitesNommees.Personnes)
            {
                if (!string.IsNullOrWhiteSpace(p.Nom))
                    personsList.Add(p.Nom.Trim());
            }
        }
        var persons = personsList.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var countries = (rich.EntitesNommees?.Lieux?.Pays ?? Array.Empty<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var cities = (rich.EntitesNommees?.Lieux?.Villes ?? Array.Empty<string>())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var eventsList = new List<string>();
        if (rich.EntitesNommees?.Evenements != null)
        {
            foreach (var ev in rich.EntitesNommees.Evenements)
            {
                if (!string.IsNullOrWhiteSpace(ev.Nom))
                    eventsList.Add(ev.Nom.Trim());
            }
        }
        var events = eventsList.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var eventDate = rich.Article?.DateEvenement ?? rich.Article?.DatePublication;

        var tagsList = new List<string>();
        if (rich.Article?.MotsCles != null) tagsList.AddRange(rich.Article.MotsCles.Select(t => t.Trim()));
        if (rich.Indexation?.TagsRecherche != null) tagsList.AddRange(rich.Indexation.TagsRecherche.Select(t => t.Trim()));
        var tags = tagsList.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        return new EntityMetadata(
            companies: companies,
            persons: persons,
            countries: countries,
            cities: cities,
            events: events,
            eventDate: eventDate,
            tags: tags
        );
    }

    // Pulls the first balanced top-level JSON object out of free-form model output.
    // Text mode has no response_format contract, so a valid payload may arrive wrapped
    // in ```json fences or padded with prose. Returning null lets the caller fall back
    // to the raw text (which then fails to parse -> empty metadata, logged as a warning).
    private static string? ExtractJsonObject(string raw)
    {
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end < 0 || end <= start)
            return null;
        return raw.Substring(start, end - start + 1);
    }

    // Temporary records matching the user's rich JSON schema format
    internal record RichArticle(
        string? Titre,
        string? SousTitre,
        string[]? Auteur,
        string? DatePublication,
        string? DateEvenement,
        string? Source,
        string? Url,
        string? Langue,
        string? TypeContenu,
        string[]? Secteur,
        string[]? MotsCles,
        string? Resume1Ligne);

    internal record RichPersonne(
        string Nom,
        string? Fonction,
        string? Organisation);

    internal record RichOrganisation(
        string Nom,
        string? Type,
        string? Pays);

    internal record RichLieux(
        string[]? Pays,
        string[]? Villes,
        string[]? Regions);

    internal record RichEvenement(
        string Nom,
        string? Date,
        string? Type);

    internal record RichInstrumentFinancier(
        string Nom,
        string? Type,
        string? Symbole);

    internal record RichEntitesNommees(
        RichPersonne[]? Personnes,
        RichOrganisation[]? Organisations,
        RichLieux? Lieux,
        RichEvenement[]? Evenements,
        RichInstrumentFinancier[]? InstrumentsFinanciers);

    internal record RichContexte(
        string[]? ThemesPrincipaux,
        string? Sentiment,
        string? PertinenceTemporelle,
        string? NiveauTechnique);

    internal record RichIndexation(
        string[]? TagsRecherche,
        string[]? CategorieMetier,
        string[]? EntitesPrioritaires);

    internal record RichMetadata(
        RichArticle? Article,
        RichEntitesNommees? EntitesNommees,
        RichContexte? Contexte,
        RichIndexation? Indexation);
}

[JsonSerializable(typeof(LlmClient.RichMetadata))]
[JsonSerializable(typeof(EntityMetadata))]
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, WriteIndented = false)]
internal partial class LlmJsonContext : JsonSerializerContext;
