import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import {
  ArticleSubject,
  MarketArticle,
  MarketInstrument,
  MarketQuote,
} from '../shared/models/market.model';

@Injectable({ providedIn: 'root' })
export class MarketService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.marketApiBaseUrl;

  getInstruments(): Observable<MarketInstrument[]> {
    return this.http.get<MarketInstrument[]>(`${this.baseUrl}/api/market/instruments`);
  }

  getQuotes(instrumentId: string, from: string, to: string): Observable<MarketQuote[]> {
    const params = new HttpParams().set('from', from).set('to', to);
    return this.http.get<MarketQuote[]>(`${this.baseUrl}/api/market/instruments/${instrumentId}/quotes`, { params });
  }

  /**
   * Published articles only — the endpoint filters on status in SQL, so there is no
   * `status` parameter to pass and no way for this caller to ask for a draft.
   */
  getPublishedArticles(language?: 'en' | 'fr'): Observable<MarketArticle[]> {
    const params = language ? new HttpParams().set('language', language) : undefined;
    return this.http.get<MarketArticle[]>(`${this.baseUrl}/api/market/articles/published`, { params });
  }

  /** 404 for a missing id and for an unpublished one — the API answers the same to both. */
  getPublishedArticle(id: string): Observable<MarketArticle> {
    return this.http.get<MarketArticle>(`${this.baseUrl}/api/market/articles/${id}`);
  }

  /**
   * The home page rail: one note per subject, newest session first, each carrying the subject's
   * move on that session, only those clearing `minMovePct`. Language is required — the API would
   * otherwise return the EN and the FR of every subject, two rows for one slot.
   */
  getArticleSubjects(
    language: 'en' | 'fr',
    minMovePct = 2,
    count = 5,
  ): Observable<ArticleSubject[]> {
    const params = new HttpParams()
      .set('language', language)
      .set('minMovePct', minMovePct)
      .set('count', count);
    return this.http.get<ArticleSubject[]>(`${this.baseUrl}/api/market/articles/subjects`, { params });
  }
}