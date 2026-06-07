import { Routes } from '@angular/router';
import { SearchComponent } from './features/search/search.component';
import { ArticleDetailComponent } from './features/article-detail/article-detail.component';

export const routes: Routes = [
  { path: '', redirectTo: 'search', pathMatch: 'full' },
  { path: 'search', component: SearchComponent },
  { path: 'article/:id', component: ArticleDetailComponent },
  { path: '**', redirectTo: 'search' },
];
