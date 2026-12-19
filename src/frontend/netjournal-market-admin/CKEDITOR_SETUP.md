# CKEditor 5 Setup — Market Admin

**Status:** Installed ✅ (2026-12-17 — earlier "Installed" claim was wrong: packages were
never in package.json; `yarn add @ckeditor/ckeditor5-angular ckeditor5` run and verified
since. ckeditor5-angular 13.1.0 peers @angular/core >=21.2.25, installed 21.2.27+)  
**License:** GPL v2 (free for open source projects)  
**Use case:** Edit AI-generated HTML articles, export to DOCX

## What Was Installed

```bash
yarn add @ckeditor/ckeditor5-angular ckeditor5
yarn add --dev @types/ckeditor
```

## Features Enabled

- **Essentials** — core editing
- **Paragraph** — text formatting
- **Heading** — H1, H2, H3, H4
- **Bold, Italic** — text emphasis
- **Link** — hyperlinks
- **Table, TableToolbar** — tables
- **Image, ImageToolbar, ImageCaption, ImageStyle** — images
- **BlockQuote** — quotes
- **List** — bullet/numbered lists
- **Indent, IndentBlock** — indentation
- **Alignment** — left, center, right, justify
- **MediaEmbed** — embed media

## Article Workflow

1. **AI generates HTML** — semantic structure (H2, H3, tables, paragraphs)
2. **Admin edits** — CKEditor 5 WYSIWYG
3. **Save** — updates `market_article.body`
4. **Publish** — marks as published
5. **Export DOCX** — uses FluentDocx library (backend)

## LLM Prompt Update Needed

The LLM should generate **semantic HTML**, not plain text:

```html
<h2>The Move</h2>
<p>Oil prices fell 2.3% as Trump signaled restraint on Iran amid fresh Hormuz shipping attacks.</p>

<h2>Context</h2>
<p>Recent tensions in the Strait of Hormuz have affected oil supply chains...</p>

<h3>Key Challenges</h3>
<p>Despite progress, several challenges remain...</p>

<table>
  <tr>
    <th>Metric</th>
    <th>Value</th>
  </tr>
  <tr>
    <td>Brent Crude</td>
    <td>$78.50 (-2.3%)</td>
  </tr>
</table>
```

## Backend API

### Update Article (already added to frontend)

```typescript
updateArticle(id: string, article: Partial<MarketArticle>): Observable<MarketArticle> {
  return this.http.put<MarketArticle>(`${this.baseUrl}/api/market/articles/${id}`, article);
}
```

**Backend needs:**

```csharp
app.MapPut("/api/market/articles/{id}", async (string id, UpdateArticleRequest request) =>
{
    // Update title and/or body
    // Keep status as 'draft' until published
    // Return updated article
});

public record UpdateArticleRequest(
    string? Title,
    string? Body  // HTML content
);
```

### Export to DOCX (to be implemented)

```csharp
[HttpPost("api/market/articles/{id}/export-docx")]
public async Task<IActionResult> ExportDocx(string id)
{
    var article = await _repo.GetArticleAsync(id);

    // Use FluentDocx to convert HTML → DOCX
    using var memoryStream = new MemoryStream();
    await FluentDocxConverter.ConvertHtmlToDocx(
        article.Title,
        article.Body,  // HTML
        memoryStream
    );

    return File(
        memoryStream,
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        $"{article.TopicKey}.docx"
    );
}
```

## Next Steps

1. ✅ CKEditor 5 installed
2. ✅ Articles component created with CKEditor
3. ⚠️ Update LLM prompt to generate HTML structure
4. ⚠️ Add backend endpoint for updating articles
5. ⚠️ Add backend endpoint for DOCX export (using FluentDocx)
6. ⚠️ Test the full workflow

## Notes

- **CKEditor 5 GPL** is free for open source projects (NetJournal is open source ✅)
- **FluentDocx** library: https://github.com/bbedis/FluentDocx
- **HTML storage** — `market_article.body` stores HTML, not plain text
- **Semantic structure** — H2, H3, tables, images for professional documents