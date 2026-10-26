namespace NetJournal.Search.Infrastructure.OpenSearch;

public class SearchMetadata
{
    public string[] Companies { get; set; } = [];
    public string[] Persons { get; set; } = [];
    public string[] Countries { get; set; } = [];
    public string[] Cities { get; set; } = [];
    public string[] Events { get; set; } = [];
    public string[] Tags { get; set; } = [];
    public string? EventDate { get; set; }
}
