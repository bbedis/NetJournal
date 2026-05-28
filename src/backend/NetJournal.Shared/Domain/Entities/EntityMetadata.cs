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
}
