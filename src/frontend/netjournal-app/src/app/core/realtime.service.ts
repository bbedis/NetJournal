import { effect, Injectable, signal } from '@angular/core';
import { environment } from '../../environments/environment';
import { HubConnection, HubConnectionBuilder } from '@microsoft/signalr';

/**
 * The `articles:new` payload — one object with fixed lowercase keys, as the Search hub sends
 * it (SPEC §4.3). `batchId` dedupes; `count` is the batch's SUCCESSES only — rows that reached
 * `annotated` or `indexed`. `failed` and `skipped` rows complete the batch but are deliberately
 * not counted (5 indexed + 5 failed of 10 → "5"), and a batch with no success at all publishes
 * nothing. CountBatchAsync is where that rule lives.
 */
export interface ArticlesNewPayload {
  batchId: string;
  count: number;
}

/**
 * The app's live channel: two hubs, one service, so no component names SignalR — the same
 * rule the admin console follows and the backend follows for its own third-party boundaries.
 *
 * News: the Search API pushes `articles:new` when a collector batch finishes being treated.
 * Market: the Market API pushes `market:changed` when market data or AI articles moved.
 *
 * Degradation is deliberate: a broker that is down costs the page its freshness and nothing
 * else. Every view already loads on its own, so `connected` is a hint, never a requirement.
 */
@Injectable({ providedIn: 'root' })
export class RealtimeService {
  /** True once the news socket is up. False before the first attempt and after a give-up. */
  connected = signal(false);

  /** Bumped on every market:changed push. The Markets view watches this and reloads. */
  marketRevision = signal(0);

  /**
   * Accumulated count of treated articles from completed batches the user has not acknowledged
   * yet. Deduped on batch id: the rare double-fire (Annotator and Indexer both seeing the
   * batch's last transition) counts once.
   */
  newArticles = signal(0);

  private readonly seenBatches = new Set<string>();
  private newsConnection: HubConnection | null = null;

  /**
   * Run `reload` whenever the market API pushes a change. Call it from a component's
   * constructor: `effect` needs an injection context, and a constructor is one. The first run
   * of the effect is skipped — loading a view for the first time is not a change.
   */
  onMarketChange(reload: () => void): void {
    effect(() => {
      if (this.marketRevision() === 0) return;
      reload();
    });
  }

  /** Clear the pending banner count. Both "Go home" and dismiss acknowledge it. */
  acknowledgeArticles(): void {
    this.newArticles.set(0);
  }

  /**
   * Deliver one completed-batch event. The hub callback delegates here so the spec can drive
   * dedupe and accumulation without a broker.
   */
  onArticlesNew(payload: ArticlesNewPayload): void {
    if (this.seenBatches.has(payload.batchId)) return;
    this.seenBatches.add(payload.batchId);
    this.newArticles.update((n) => n + payload.count);
  }

  connect(): void {
    if (this.newsConnection !== null) return;

    // withCredentials defaults to TRUE in @microsoft/signalr, which makes the negotiate
    // preflight fail against a CORS policy that does not allow credentials. Neither hub
    // carries auth, so the honest fix is to stop sending them (same as the admin console).
    const news = this.buildHub(`${environment.apiBaseUrl}/hubs/news`);
    news.on('articles:new', (payload: ArticlesNewPayload) => this.onArticlesNew(payload));
    news.onreconnected(() => this.connected.set(true));
    news.onclose(() => this.connected.set(false));
    this.newsConnection = news;
    news
      .start()
      .then(() => this.connected.set(true))
      .catch(() => this.connected.set(false));

    // The market leg degrades in silence: its socket state is not surfaced anywhere — the
    // Markets page reloads on its own and simply misses freshness while the broker is down.
    const market = this.buildHub(`${environment.marketApiBaseUrl}/hubs/market`);
    market.on('market:changed', () => this.marketRevision.update((n) => n + 1));
    market.start().catch(() => { /* freshness is a hint, never a requirement */ });
  }

  /** Seam for the spec: a fake HubConnection is injected by overriding this. */
  protected buildHub(url: string): HubConnection {
    return new HubConnectionBuilder()
      .withUrl(url, { withCredentials: false })
      .withAutomaticReconnect()
      .build();
  }
}