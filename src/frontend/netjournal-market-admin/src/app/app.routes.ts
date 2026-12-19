import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    redirectTo: '/dashboard',
    pathMatch: 'full'
  },
  {
    path: 'dashboard',
    loadComponent: () => import('./features/dashboard/dashboard.component').then(m => m.DashboardComponent)
  },
  {
    path: 'providers',
    loadComponent: () => import('./features/providers/providers.component').then(m => m.ProvidersComponent)
  },
  {
    path: 'instruments',
    loadComponent: () => import('./features/instruments/instruments.component').then(m => m.InstrumentsComponent)
  },
  {
    path: 'quotes',
    loadComponent: () => import('./features/quotes/quotes.component').then(m => m.QuotesComponent)
  },
  {
    path: 'runs',
    loadComponent: () => import('./features/runs/runs.component').then(m => m.RunsComponent)
  },
  {
    path: 'articles',
    loadComponent: () => import('./features/articles/articles.component').then(m => m.ArticlesComponent)
  }
];