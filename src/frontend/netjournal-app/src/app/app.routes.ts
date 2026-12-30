import { Routes } from '@angular/router';
import { SearchComponent } from './features/search/search.component';
import { ArticleDetailComponent } from './features/article-detail/article-detail.component';
import { MarketsComponent } from './features/markets/markets.component';
import { MarketArticleDetailComponent } from './features/markets/market-article-detail.component';

export const routes: Routes = [
  { path: '', redirectTo: 'search', pathMatch: 'full' },
  { path: 'search', component: SearchComponent },
  { path: 'article/:id', component: ArticleDetailComponent },
  // Before 'markets' so the concrete segment is not shadowed by the parent route.
  { path: 'markets/articles/:id', component: MarketArticleDetailComponent },
  { path: 'markets', component: MarketsComponent },
  { path: '**', redirectTo: 'search' },
];
