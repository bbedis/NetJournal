import { effect, Injectable, signal } from '@angular/core';
import { environment } from '../../environments/environment';
import { HubConnection, HubConnectionBuilder } from '@microsoft/signalr';

/**
 * The console's live channel. One event, no payload: the API says "market data moved" and every
 * view reloads what it is showing. The client lives here so no component names SignalR — the
 * same rule the backend follows for its own third-party boundaries.
 *
 * Degradation is deliberate: a broker that is down, or a console opened against an API without
 * one, costs the page its freshness and nothing else. Every view already loads on its own, so
 * `connected` is a hint, never a requirement.
 */
@Injectable({ providedIn: 'root' })
export class MarketRealtimeService {
  /** True once the socket is up. False before the first attempt and after a give-up. */
  connected = signal(false);

  /** Bumped on every server push. Views watch this and reload. */
  revision = signal(0);

  private connection: HubConnection | null = null;

  /**
   * Run `reload` whenever the API pushes a change. Call it from a component's constructor:
   * `effect` needs an injection context, and a constructor is one. The first run of the effect
   * is skipped — loading a view for the first time is not a change.
   */
  onMarketChange(reload: () => void): void {
    effect(() => {
      if (this.revision() === 0) return;
      reload();
    });
  }

  connect(): void {
    if (this.connection !== null) return;

    const connection = new HubConnectionBuilder()
      // withCredentials defaults to TRUE in @microsoft/signalr (HttpConnection.js), which makes
      // the negotiate preflight fail against a CORS policy that does not allow credentials.
      // The hub carries no auth, so the honest fix is to stop sending them.
      .withUrl(`${environment.apiBaseUrl}/hubs/market`, { withCredentials: false })
      .withAutomaticReconnect()
      .build();

    connection.on('market:changed', () => this.revision.update(n => n + 1));
    connection.onreconnected(() => this.connected.set(true));
    connection.onclose(() => this.connected.set(false));

    this.connection = connection;

    connection
      .start()
      .then(() => this.connected.set(true))
      .catch(() => this.connected.set(false));
  }
}