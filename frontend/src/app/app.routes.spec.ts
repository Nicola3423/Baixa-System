import { Type } from '@angular/core';
import { authGuard } from './core/guards/auth.guard';
import { routes } from './app.routes';

describe('application routes', () => {
  it('protege o shell e mantém as rotas funcionais esperadas', () => {
    const shell = routes.find((route) => route.path === '');

    expect(shell?.canActivate).toContain(authGuard);
    expect(shell?.children?.map((route) => route.path)).toEqual([
      '',
      'produtos',
      'produtos/novo',
      'produtos/:id/editar',
      'notas',
      'notas/nova',
      'notas/:id/editar',
    ]);
    expect(routes.at(-1)?.path).toBe('**');
  });

  it('resolve todos os componentes lazy sem erro', async () => {
    const login = routes.find((route) => route.path === 'login');
    const shell = routes.find((route) => route.path === '');
    const loaders = [
      login?.loadComponent,
      shell?.loadComponent,
      ...(shell?.children?.map((route) => route.loadComponent).filter(Boolean) ?? []),
    ] as Array<() => Promise<Type<unknown>>>;

    const components = await Promise.all(loaders.map((load) => load()));

    expect(components.map((component) => component.name)).toEqual([
      'LoginComponent',
      'AppShellComponent',
      'ProdutoListComponent',
      'ProdutoFormComponent',
      'ProdutoFormComponent',
      'NotaListComponent',
      'NotaFormComponent',
      'NotaFormComponent',
    ]);
  });
});
