import { Routes } from '@angular/router';
import { authGuard } from './core/guards/auth.guard';

export const routes: Routes = [
  {
    path: 'login',
    loadComponent: () => import('./core/auth/login.component').then((m) => m.LoginComponent),
  },
  {
    path: '',
    canActivate: [authGuard],
    loadComponent: () => import('./shared/components/app-shell.component').then((m) => m.AppShellComponent),
    children: [
      { path: '', pathMatch: 'full', redirectTo: 'produtos' },
      {
        path: 'produtos',
        loadComponent: () => import('./features/produtos/pages/produto-list.component').then((m) => m.ProdutoListComponent),
      },
      {
        path: 'produtos/novo',
        loadComponent: () => import('./features/produtos/pages/produto-form.component').then((m) => m.ProdutoFormComponent),
      },
      {
        path: 'produtos/:id/editar',
        loadComponent: () => import('./features/produtos/pages/produto-form.component').then((m) => m.ProdutoFormComponent),
      },
      {
        path: 'notas',
        loadComponent: () => import('./features/notas/pages/nota-list.component').then((m) => m.NotaListComponent),
      },
      {
        path: 'notas/nova',
        loadComponent: () => import('./features/notas/pages/nota-form.component').then((m) => m.NotaFormComponent),
      },
      {
        path: 'notas/:id/editar',
        loadComponent: () => import('./features/notas/pages/nota-form.component').then((m) => m.NotaFormComponent),
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
