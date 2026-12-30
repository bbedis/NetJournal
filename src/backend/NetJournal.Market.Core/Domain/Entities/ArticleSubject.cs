namespace NetJournal.Market.Domain.Entities;

/// <summary>
/// A published note plus the move that made it newsworthy: the day-over-close change of its own
/// subject, measured on its own session date.
///
/// That date is the point. Today's variation is a different number — an article written about
/// 17 December is a snapshot of 17 December, and ranking it by what the ticker did this morning
/// would make the list change under the reader. <see cref="MovePct"/> is fixed history, and it is
/// the same figure for the EN and the FR row of a subject, so switching language can change the
/// words and never <c>which</c> notes are listed.
/// </summary>
/// <param name="Article">The note itself.</param>
/// <param name="Symbol">The subject, parsed from <c>topic_key</c>.</param>
/// <param name="SessionDate">The session the note is about.</param>
/// <param name="MovePct">
/// (close − previous close) / previous close × 100 on <see cref="SessionDate"/>. Never null here:
/// a subject with no prior close has no measurable move and so cannot qualify for the list.
/// </param>
public record ArticleSubject(
    MarketArticle Article,
    string Symbol,
    DateOnly SessionDate,
    decimal MovePct);