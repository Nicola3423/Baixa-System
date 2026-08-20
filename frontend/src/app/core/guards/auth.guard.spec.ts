import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, provideRouter, Router, RouterStateSnapshot, UrlTree } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { authGuard } from './auth.guard';

describe('authGuard', () => {
  let auth: jasmine.SpyObj<AuthService>;

  beforeEach(() => {
    auth = jasmine.createSpyObj<AuthService>('AuthService', ['isAuthenticated']);
    TestBed.configureTestingModule({
      providers: [provideRouter([]), { provide: AuthService, useValue: auth }],
    });
  });

  it('permite uma sessão autenticada', () => {
    auth.isAuthenticated.and.returnValue(true);

    const result = execute('/notas');

    expect(result).toBeTrue();
  });

  it('redireciona para login preservando a URL solicitada', () => {
    auth.isAuthenticated.and.returnValue(false);

    const result = execute('/produtos/novo') as UrlTree;
    const serialized = TestBed.inject(Router).serializeUrl(result);

    expect(serialized).toBe('/login?returnUrl=%2Fprodutos%2Fnovo');
  });

  function execute(url: string): boolean | UrlTree {
    return TestBed.runInInjectionContext(() => authGuard(
      {} as ActivatedRouteSnapshot,
      { url } as RouterStateSnapshot,
    )) as boolean | UrlTree;
  }
});
