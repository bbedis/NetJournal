namespace NetJournal.Shared.Domain.Entities;

public record EntityMetadata
{
    public string[] Companies { get; }
    public string[] Persons { get; }
    public string[] Countries { get; }
    public string[] Cities { get; }
    public string[] Events { get; }
    public string? EventDate { get; }
    public string[] Tags { get; }

    public EntityMetadata(
        string[]? companies = null,
        string[]? persons = null,
        string[]? countries = null,
        string[]? cities = null,
        string[]? events = null,
        string? eventDate = null,
        string[]? tags = null)
    {
        Companies = companies ?? [];
        Persons = persons ?? [];
        Countries = countries ?? [];
        Cities = cities ?? [];
        Events = events ?? [];
        EventDate = eventDate;
        Tags = tags ?? [];
    }

    public static EntityMetadata Empty => new();

    // True when every facet is empty — used by LlmClient to treat a fully-empty extraction
    // as a transient (cold-start / truncated LLM response) worth retrying, rather than a real
    // "article has no entities" result (news is essentially never entity-free).
    public bool IsEmpty =>
        Companies.Length == 0 && Persons.Length == 0 && Countries.Length == 0 &&
        Cities.Length == 0 && Events.Length == 0 && Tags.Length == 0 && EventDate is null;
}
