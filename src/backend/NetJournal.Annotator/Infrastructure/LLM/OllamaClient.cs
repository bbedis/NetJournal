using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using NetJournal.Shared.Domain.Entities;

namespace NetJournal.Annotator.Infrastructure.LLM;

public partial class OllamaClient(IHttpClientFactory httpClientFactory, IConfiguration config) : IOllamaClient
{
    private readonly string _model = config["Ollama:Model"] ?? "qwen2.5:7b";

    public async Task<EntityMetadata> ExtractAsync(string content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(content))
            return EntityMetadata.Empty;

        var prompt = $"Extract entities from this text and return ONLY raw JSON (no markdown, no explanations):\n\n{content}\n\nReturn format: {{\"companies\":[],\"persons\":[],\"countries\":[],\"cities\":[],\"events\":[],\"event_date\":\"YYYY-MM-DD or null\",\"tags\":[]}}";

        var client = httpClientFactory.CreateClient("ollama");
        var requestBody = new
        {
            model = _model,
            prompt,
            format = "json",
            stream = false
        };

        var response = await client.PostAsJsonAsync(
            "/api/generate",
            requestBody,
            ct);

        response.EnsureSuccessStatusCode();

        var result = await response.Content.ReadFromJsonAsync<OllamaResponse>(ct)
            ?? throw new InvalidOperationException("Ollama returned empty response");

        var json = ExtractJson(result.Response);
        var metadata = JsonSerializer.Deserialize(json, AppJsonContext.Default.EntityMetadata)
            ?? EntityMetadata.Empty;

        return metadata;
    }

    private static string ExtractJson(string input)
    {
        var match = JsonRegex().Match(input);
        return match.Success ? match.Value : input;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\{[\s\S]*\}", System.Text.RegularExpressions.RegexOptions.Compiled)]
    private static partial Regex JsonRegex();

    private record OllamaResponse(string Response);

    [JsonSerializable(typeof(EntityMetadata))]
    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, WriteIndented = false)]
    internal partial class AppJsonContext : JsonSerializerContext;
}
