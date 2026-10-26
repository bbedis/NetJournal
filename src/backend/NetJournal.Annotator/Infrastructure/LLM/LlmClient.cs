using System;
using System.ClientModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using OpenAI;
using OpenAI.Chat;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Annotator.Infrastructure.LLM;

public class LlmClient : ILlmClient
{
    private readonly ChatClient _chatClient;

    public LlmClient(IConfiguration config)
    {
        var endpoint = config["Llm:Endpoint"] ?? "http://localhost:11434/v1";
        var model = config["Llm:Model"] ?? "gpt-oss:20b";

        var options = new OpenAIClientOptions { Endpoint = new Uri(endpoint) };
        var openAiClient = new OpenAIClient(new ApiKeyCredential("dummy-key"), options);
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
            MaxOutputTokenCount = 1500, // Expanded token count for rich JSON output
            ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat()
        };

        var response = await _chatClient.CompleteChatAsync(messages, options, ct);
        
        if (response?.Value?.Content == null || response.Value.Content.Count == 0)
            return EntityMetadata.Empty;

        var rawJson = response.Value.Content[0].Text;
        Console.WriteLine($"[DEBUG] Raw JSON: {rawJson}");

        if (string.IsNullOrWhiteSpace(rawJson))
            return EntityMetadata.Empty;

        RichMetadata? rich;
        try
        {
            rich = JsonSerializer.Deserialize(rawJson, LlmJsonContext.Default.RichMetadata);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"[WARN] LLM returned invalid or malformed JSON, falling back to empty metadata: {ex.Message}");
            return EntityMetadata.Empty;
        }

        if (rich == null)
            return EntityMetadata.Empty;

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
