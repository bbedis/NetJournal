namespace NetJournal.Market.Domain.Messages;

/// <summary>
/// "Market data moved — tell the consoles." Published by whichever process did the work (the
/// collect CronJob, the article writer, the API itself) and consumed by the API, which is the
/// only process holding the SignalR hub. <see cref="Source"/> names the origin so a log can be
/// read; the payload deliberately carries no entities, so nothing sensitive can leak through a
/// push and the console never has to interpret a server-sent row.
/// </summary>
public record MarketChangedMessage(string Source);