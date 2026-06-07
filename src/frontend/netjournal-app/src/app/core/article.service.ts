import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { Article, SearchResult } from '../shared/models/article.model';
import { ArticleSearchQuery } from '../shared/models/search-query.model';

@Injectable({ providedIn: 'root' })
export class ArticleService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.apiBaseUrl;

  search(query: ArticleSearchQuery): Observable<SearchResult> {
    let params = new HttpParams()
      .set('page', String(query.page))
      .set('pageSize', String(query.pageSize));

    if (query.query) {
      params = params.set('query', query.query);
    }
    if (query.companies?.length) {
      params = params.set('companies', query.companies.join(','));
    }
    if (query.persons?.length) {
      params = params.set('persons', query.persons.join(','));
    }
    if (query.countries?.length) {
      params = params.set('countries', query.countries.join(','));
    }
    if (query.cities?.length) {
      params = params.set('cities', query.cities.join(','));
    }
    if (query.events?.length) {
      params = params.set('events', query.events.join(','));
    }
    if (query.tags?.length) {
      params = params.set('tags', query.tags.join(','));
    }
    if (query.fromDate) {
      params = params.set('fromDate', query.fromDate);
    }
    if (query.toDate) {
      params = params.set('toDate', query.toDate);
    }

    return this.http.get<SearchResult>(`${this.baseUrl}/api/articles`, { params });
  }

  getById(id: string): Observable<Article> {
    return this.http.get<Article>(`${this.baseUrl}/api/articles/${id}`);
  }
}
