import { TestBed } from '@angular/core/testing';
import { AuthService } from './auth.service';

function tokenWithExpiration(expiration: number): string {
  const payload = btoa(JSON.stringify({ sub: 'tester', exp: expiration }))
    .replace(/=/g, '')
    .replace(/\+/g, '-')
    .replace(/\//g, '_');
  return `header.${payload}.signature`;
}

describe('AuthService', () => {
  let service: AuthService;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({});
    service = TestBed.inject(AuthService);
  });

  afterEach(() => sessionStorage.clear());

  it('normaliza, persiste e devolve um JWT ainda válido', () => {
    const token = tokenWithExpiration(Math.floor(Date.now() / 1000) + 3600);

    expect(service.login(`Bearer ${token}`)).toBeTrue();
    expect(service.token()).toBe(token);
    expect(service.isAuthenticated()).toBeTrue();
    expect(sessionStorage.getItem('korpo.access_token')).toBe(token);
  });

  it('recusa tokens expirados ou malformados', () => {
    const expired = tokenWithExpiration(Math.floor(Date.now() / 1000) - 1);

    expect(service.login(expired)).toBeFalse();
    expect(service.login('isto-nao-e-um-jwt')).toBeFalse();
    expect(service.token()).toBeNull();
    expect(service.isAuthenticated()).toBeFalse();
  });

  it('remove o token ao encerrar a sessão', () => {
    const token = tokenWithExpiration(Math.floor(Date.now() / 1000) + 3600);
    service.login(token);

    service.logout();

    expect(service.token()).toBeNull();
    expect(sessionStorage.getItem('korpo.access_token')).toBeNull();
  });
});
