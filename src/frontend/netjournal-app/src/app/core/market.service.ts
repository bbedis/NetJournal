import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { MarketInstrument, MarketQuote } from '../shared/models/market.model';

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
}