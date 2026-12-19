import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';

// Field names mirror the backend records (NetJournal.Market/Domain/Entities) as serialized
// by ASP.NET minimal APIs (camelCase). GET /articles takes no status filter — filter client-side.

export interface MarketProvider {
  id: string;
  name: string;
  baseUrl: string;
  authHeader: string | null;
  ratePerMin: number | null;
  ratePerDay: number | null;
  ratePerMonth: number | null;
  enabled: boolean;
}

export interface MarketInstrument {
  id: string;
  symbol: string;
  name: string;
  kind: string;
  continent: string | null;
  country: string | null;
  currency: string | null;
  providerId: string;
  fetchFrequency: string;
  enabled: boolean;
  lastFetchedAt: string | null;
  nextAttemptAt: string | null;
}

export interface MarketQuote {
  id: string;
  instrumentId: string;
  quoteDate: string;
  open: number | null;
  high: number | null;
  low: number | null;
  close: number;
  volume: number | null;
  currency: string | null;
  provider: string;
  collectedAt: string;
}

export interface MarketRun {
  id: string;
  runMode: string;
  startedAt: string;
  finishedAt: string | null;
  status: string;
  instrumentsTotal: number;
  quotesWritten: number;
  errors: string; // JSONB array serialized as string
}

export interface MarketArticle {
  id: string;
  topicKey: string;
  language: string;
  title: string;
  body: string; // HTML
  status: string;
  model: string;
  instruments: string; // JSONB provenance
  newsRefs: string; // JSONB provenance
  publishedAt: string | null;
  /** Set by the API while an async rewrite runs; null when the row is idle. */
  regeneratingAt: string | null;
}

@Injectable({
  providedIn: 'root'
})
export class MarketApiService {
  private http = inject(HttpClient);
  private baseUrl = environment.apiBaseUrl;

  // Liveness. The API's root route answers a plain string (Program.cs "/"); anything else
  // means the console is looking at a dead or misdirected backend.
  health(): Observable<string> {
    return this.http.get(`${this.baseUrl}/`, { responseType: 'text' });
  }

  // Providers
  getProviders(): Observable<MarketProvider[]> {
    return this.http.get<MarketProvider[]>(`${this.baseUrl}/api/market/providers`);
  }

  createProvider(provider: ProviderRequest): Observable<MarketProvider> {
    return this.http.post<MarketProvider>(`${this.baseUrl}/api/market/providers`, provider);
  }

  updateProvider(id: string, provider: ProviderRequest): Observable<MarketProvider> {
    return this.http.put<MarketProvider>(`${this.baseUrl}/api/market/providers/${id}`, provider);
  }

  // 204 on success. A provider still referenced by an instrument is refused with a 400 that
  // names the count — the console surfaces that message rather than guessing.
  deleteProvider(id: string): Observable<void> {
    return this.http.delete<void>(`${this.baseUrl}/api/market/providers/${id}`);
  }

  // Instruments
  getInstruments(): Observable<MarketInstrument[]> {
    return this.http.get<MarketInstrument[]>(`${this.baseUrl}/api/market/instruments`);
  }

  createInstrument(instrument: InstrumentRequest): Observable<MarketInstrument> {
    return this.http.post<MarketInstrument>(`${this.baseUrl}/api/market/instruments`, instrument);
  }

  updateInstrument(id: string, instrument: InstrumentRequest): Observable<MarketInstrument> {
    return this.http.put<MarketInstrument>(`${this.baseUrl}/api/market/instruments/${id}`, instrument);
  }

  // 204 on success. An instrument with collected quotes is refused with a 400: the history is
  // the reason to keep it, so disabling is the supported way to retire one.
  deleteInstrument(id: string): Observable<void> {
    return this.http.delete<void>(`${this.baseUrl}/api/market/instruments/${id}`);
  }

  testInstrument(id: string): Observable<MarketQuote> {
    return this.http.post<MarketQuote>(`${this.baseUrl}/api/market/instruments/${id}/test`, {});
  }

  // Quotes — nested under the instrument (GET /api/market/instruments/{id}/quotes?from&to)
  getQuotes(instrumentId: string, from?: string, to?: string): Observable<MarketQuote[]> {
    let params = new HttpParams();
    if (from) params = params.set('from', from);
    if (to) params = params.set('to', to);
    return this.http.get<MarketQuote[]>(`${this.baseUrl}/api/market/instruments/${instrumentId}/quotes`, { params });
  }

  // Runs
  getRuns(): Observable<MarketRun[]> {
    return this.http.get<MarketRun[]>(`${this.baseUrl}/api/market/runs`);
  }

  triggerCollect(): Observable<unknown> {
    return this.http.post(`${this.baseUrl}/api/market/collect/trigger`, {});
  }

  // Articles — no status filter server-side
  getArticles(): Observable<MarketArticle[]> {
    return this.http.get<MarketArticle[]>(`${this.baseUrl}/api/market/articles`);
  }

  publishArticle(id: string): Observable<MarketArticle> {
    return this.http.post<MarketArticle>(`${this.baseUrl}/api/market/articles/${id}/publish`, {});
  }

  rejectArticle(id: string): Observable<MarketArticle> {
    return this.http.post<MarketArticle>(`${this.baseUrl}/api/market/articles/${id}/reject`, {});
  }

  // Draft edit. Both fields are optional; the review dialog sends the body it changed.
  updateArticle(id: string, article: { title?: string; body?: string }): Observable<MarketArticle> {
    return this.http.put<MarketArticle>(`${this.baseUrl}/api/market/articles/${id}`, article);
  }

  // Drafts only. Answers 202 as soon as the rewrite is queued — the pass itself is one full
  // LLM call and runs server-side. Poll getArticles() and watch regeneratingAt clear.
  regenerateArticle(id: string): Observable<MarketArticle> {
    return this.http.post<MarketArticle>(`${this.baseUrl}/api/market/articles/${id}/regenerate`, {});
  }
}

export interface ProviderRequest {
  name: string;
  baseUrl: string;
  authHeader?: string | null;
  ratePerMin?: number | null;
  ratePerDay?: number | null;
  ratePerMonth?: number | null;
  enabled: boolean;
}

export interface InstrumentRequest {
  symbol: string;
  name: string;
  kind: string;
  continent?: string | null;
  country?: string | null;
  currency?: string | null;
  providerId?: string;
  fetchFrequency?: string;
  enabled: boolean;
}