import { Routes } from '@angular/router';
import { SearchComponent } from './features/search/search.component';
import { ArticleDetailComponent } from './features/article-detail/article-detail.component';
import { MarketsComponent } from './features/markets/markets.component';

export const routes: Routes = [
  { path: '', redirectTo: 'search', pathMatch: 'full' },
  { path: 'search', component: SearchComponent },
  { path: 'article/:id', component: ArticleDetailComponent },
  { path: 'markets', component: MarketsComponent },
  { path: '**', redirectTo: 'search' },
];
