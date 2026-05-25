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
Puis ton reader :
using System.ServiceModel.Syndication;
using System.Xml;

public sealed class RssReader(HttpClient httpClient)
{
    public async Task<IReadOnlyList<RssItem>> ReadAsync(
        string url,
        CancellationToken ct = default)
    {
        await using var stream =
            await httpClient.GetStreamAsync(url, ct);

        using var reader =
            XmlReader.Create(stream);

        var feed = SyndicationFeed.Load(reader);

        return feed.Items
            .Select(item =>
            {
                var content =
                    (item.Content as TextSyndicationContent)
                    ?.Text;

                var summary =
                    item.Summary?.Text;

                return new RssItem(
                    Id:
                        item.Id,

                    Title:
                        item.Title?.Text ?? "",

                    Link:
                        item.Links
                            .FirstOrDefault()
                            ?.Uri
                            .ToString(),

                    Summary:
                        summary,

                    Content:
                        content,

                    Author:
                        item.Authors
                            .FirstOrDefault()
                            ?.Name,

                    PublishedAt:
                        item.PublishDate,

                    Categories:
                        item.Categories
                            .Select(x => x.Name)
                            .ToList());
            })
            .ToList();
    }
}
Quelques subtilités importantes :
item.Content peut être :
TextSyndicationContent
XmlSyndicationContent
null
Très souvent :
blogs → Summary rempli
WordPress → contenu HTML dans extensions
Atom → Content
RSS basiques → seulement Description
Du coup beaucoup font un fallback :
var content =
    (item.Content as TextSyndicationContent)?.Text
    ?? item.Summary?.Text;
Ça évite les articles vides.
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