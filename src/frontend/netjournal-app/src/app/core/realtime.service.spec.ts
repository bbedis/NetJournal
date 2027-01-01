import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { HubConnection } from '@microsoft/signalr';
import { RealtimeService } from './realtime.service';

/**
 * A fake hub: records the callbacks the service registers so the spec can fire them. The
 * real @microsoft/signalr client is never built — `buildHub` is the seam.
 */
class FakeHub {
  readonly handlers = new Map<string, (...args: any[]) => void>();
  private reconnectHandler: (() => void) | null = null;
  private closeHandler: (() => void) | null = null;
  startCount = 0;
  failStart = false;

  on(method: string, handler: (...args: any[]) => void): void {
    this.handlers.set(method, handler);
  }

  onreconnected(handler: () => void): void {
    this.reconnectHandler = handler;
  }

  onclose(handler: () => void): void {
    this.closeHandler = handler;
  }

  start(): Promise<void> {
    this.startCount++;
    return this.failStart ? Promise.reject(new Error('broker down')) : Promise.resolve();
  }

  fire(method: string, ...args: any[]): void {
    this.handlers.get(method)?.(...args);
  }

  fireReconnect(): void {
    this.reconnectHandler?.();
  }

  fireClose(): void {
    this.closeHandler?.();
  }
}

class TestRealtimeService extends RealtimeService {
  readonly hubs: FakeHub[] = [];
  failNewsStart = false;

  protected override buildHub(_url: string): HubConnection {
    const hub = new FakeHub();
    // The news hub is built first; the flag targets it specifically.
    hub.failStart = this.hubs.length === 0 && this.failNewsStart;
    this.hubs.push(hub);
    return hub as unknown as HubConnection;
  }
}

/** The production shape: a component's constructor registers onMarketChange. */
@Component({ template: '' })
class MarketWatchHost {
  reloads = 0;

  constructor(realtime: RealtimeService) {
    realtime.onMarketChange(() => this.reloads++);
  }
}

/** Let the hub's start() promise chain settle (no fakeAsync: this runner has no ProxyZone). */
const settle = (): Promise<void> => new Promise((resolve) => setTimeout(resolve, 0));

describe('RealtimeService', () => {
  let service: TestRealtimeService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [{ provide: RealtimeService, useClass: TestRealtimeService }],
    });
    service = TestBed.inject(RealtimeService) as TestRealtimeService;
  });

  describe('connect()', () => {
    it('builds both hubs and marks connected when the news socket is up', async () => {
      service.connect();
      await settle();
      expect(service.hubs.length).toBe(2);
      expect(service.hubs[0].startCount).toBe(1);
      expect(service.hubs[1].startCount).toBe(1);
      expect(service.connected()).toBe(true);
    });

    it('keeps connected false when the news broker is down (freshness is a hint)', async () => {
      service.failNewsStart = true;
      service.connect();
      await settle();
      expect(service.connected()).toBe(false);
    });

    it('connects only once', async () => {
      service.connect();
      await settle();
      service.connect();
      await settle();
      expect(service.hubs.length).toBe(2);
    });

    it('drops connected on close and restores it on reconnect', async () => {
      service.connect();
      await settle();
      expect(service.connected()).toBe(true);
      service.hubs[0].fireClose();
      expect(service.connected()).toBe(false);
      service.hubs[0].fireReconnect();
      expect(service.connected()).toBe(true);
    });
  });

  describe('articles:new', () => {
    it('counts a batch once even when announced twice (the rare double-fire)', () => {
      service.onArticlesNew({ batchId: 'b1', count: 11 });
      service.onArticlesNew({ batchId: 'b1', count: 11 });
      expect(service.newArticles()).toBe(11);
    });

    it('accumulates distinct batches', () => {
      service.onArticlesNew({ batchId: 'b1', count: 11 });
      service.onArticlesNew({ batchId: 'b2', count: 5 });
      expect(service.newArticles()).toBe(16);
    });

    it('routes the hub payload through the same dedupe path', async () => {
      service.connect();
      await settle();
      service.hubs[0].fire('articles:new', { batchId: 'b9', count: 3 });
      service.hubs[0].fire('articles:new', { batchId: 'b9', count: 3 });
      expect(service.newArticles()).toBe(3);
    });

    it('acknowledge clears the pending count', () => {
      service.onArticlesNew({ batchId: 'b1', count: 11 });
      service.acknowledgeArticles();
      expect(service.newArticles()).toBe(0);
    });
  });

  describe('market:changed', () => {
    it('bumps the revision on every push', async () => {
      service.connect();
      await settle();
      service.hubs[1].fire('market:changed');
      service.hubs[1].fire('market:changed');
      expect(service.marketRevision()).toBe(2);
    });

    it('onMarketChange skips the first run and reloads on a push', async () => {
      const fixture = TestBed.createComponent(MarketWatchHost);
      // detectChanges flushes the effect scheduler (the shape search.component.spec relies on).
      fixture.detectChanges();
      const host = fixture.componentInstance;
      expect(host.reloads).toBe(0);

      service.connect();
      await settle();
      service.hubs[1].fire('market:changed');
      fixture.detectChanges();
      expect(host.reloads).toBe(1);
    });
  });
});