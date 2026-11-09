import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../environments/environment';
import { Article, SearchResult } from '../shared/models/article.model';
import { ArticleSearchQuery } from '../shared/models/search-query.model';

@Injectable({ providedIn: 'root' })
export class ArticleService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = environment.apiBaseUrl;

  search(query: ArticleSearchQuery): Observable<SearchResult> {
    return this.http.post<SearchResult>(`${this.baseUrl}/api/articles/search`, query);
  }

  getById(id: string): Observable<Article> {
    return this.http.get<Article>(`${this.baseUrl}/api/articles/${id}`);
  }
}
