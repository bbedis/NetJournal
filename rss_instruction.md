> MAJ 2026-11-20 — le reader réel ne fait plus appel à `System.ServiceModel.Syndication` ;
> il passe par `CodeHollow.FeedReader` (voir l'exemple ci-dessous). Raison : Syndication
> rejetait les pubDate réels "UTC"/"+0200"/"-0500" (XmlException → feed entier perdu).
> Source : `src/backend/NetJournal.Collector/Infrastructure/Sources/RssReader.cs`.

Pour un vrai RSS Reader, ton modèle est trop minimaliste. Selon les flux, tu peux avoir :
Title
Link
Summary (description courte)
Content (article complet ou HTML)
Author
PublishedAt
Categories
Image
Id
Source
Le piège : RSS et Atom n’exposent pas tous les champs de la même façon. Content n’est pas toujours présent.
Une version plus réaliste :
public sealed record RssItem(
    string Id,
    string Title,
    string? Link,
    string? Summary,
    string? Content,
    string? Author,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<string> Categories);
Puis ton reader — la version RÉELLE
(`src/backend/NetJournal.Collector/Infrastructure/Sources/RssReader.cs`) passe par
`CodeHollow.FeedReader`, PAS `System.ServiceModel.Syndication`. Motif : Syndication ne
reconnaissait que les designateurs "GMT"/"Z" de pubDate et lèchait une `XmlException`
sur "UTC"/"+0200"/"-0500" (flux FR/US réels) → le feed entier partait en SILENCE. Le
fetch, le conditional GET (ETag/Last-Modified), le guard 5 MiB et le User-Agent honnête
vivent dans le `ConditionalFetcher` injecté ; le reader ne garde que le parse.

using System.Globalization;
using System.IO;
using CodeHollow.FeedReader;

public async Task<IReadOnlyList<RssItem>> ReadAsync(string url, CancellationToken ct = default)
{
    var bytes = await fetcher.FetchAsync(ct);        // ConditionalFetcher
    if (bytes.Kind != FetchResultKind.Content || bytes.Content is null)
        return [];

    // pubDate parsé sous la culture du thread : fr-FR faussait un flux valide. On épingle
    // InvariantCulture autour du parse synchro — pas d'await dans la fenêtre, donc sous le
    // fan-out parallèle chaque task pose/restaure sur son propre thread (pas d'interleave).
    var previous = CultureInfo.CurrentCulture;
    try
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var feed = FeedReader.ReadFromStream(new MemoryStream(bytes.Content));
        return feed.Items
            .Select(item =>
            {
                // fallback contenu vide -> Description
                var content = string.IsNullOrWhiteSpace(item.Content)
                    ? item.Description
                    : item.Content;

                return new RssItem(
                    Id:          item.Id,
                    Title:       item.Title ?? "",
                    Link:        item.Link ?? item.Id,
                    Summary:     item.Description,
                    Content:     content,
                    Author:      item.Authors.FirstOrDefault()?.Name,
                    PublishedAt: ToUtcInstant(item.PublishingDate),
                    Categories:  item.Categories.Select(c => c.Name).ToList());
            })
            .Where(i => !string.IsNullOrWhiteSpace(i.Link))
            .ToList();
    }
    finally
    {
        CultureInfo.CurrentCulture = previous;
    }
}

// Gotcha non-évidant : CodeHollow renvoie la VALEUR UTC correcte mais un Kind non-Utc
// (Local/Unspecified). Stocké dans une colonne timestamptz Postgres, Npgsql le
// ré-interprète par Kind. On estampille Kind=Utc avec SpecifyKind — PAS ToUniversalTime
// (la valeur est déjà UTC ; un convert ré-shift de 2h).
static DateTime? ToUtcInstant(DateTime? d)
    => d is null ? null : DateTime.SpecifyKind(d.Value, DateTimeKind.Utc);
Quelques subtilités importantes :
`CodeHollow` normalise RSS 2.0 / RSS 1.0 / Atom / JSON Feed en champs string, donc
plus de `TextSyndicationContent` / `XmlSyndicationContent` : on a `item.Content` et
`item.Description`. Beaucoup font le fallback (contenu vide -> Description) :
var content =
    string.IsNullOrWhiteSpace(item.Content)
        ? item.Description
        : item.Content;
Ça évite les articles vides (blogs/Atom → Content ; RSS basique → Description only).
Encore un point moderne : Content contient souvent du HTML brut :
<p>Hello</p>
<img src="...">
Ne fais pas :
string Content
→ affichage direct sans sanitation.
Si tu affiches côté web :
var sanitized =
    sanitizer.Sanitize(content);
avec HtmlSanitizer
Sinon un flux RSS malveillant peut injecter du HTML dangereux.
En pratique, pour une appli style Feedly / Inoreader, j’ajoute aussi :
public sealed record RssItem(
    string Id,
    string SourceName,
    string Title,
    string? Link,
    string? Summary,
    string? Content,
    string? Author,
    string? ImageUrl,
    DateTimeOffset? PublishedAt,
    IReadOnlyList<string> Categories);
Parce que l’image (media:content, enclosure) devient vite utile.