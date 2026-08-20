import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Router } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { errorInterceptor } from './error.interceptor';

describe('errorInterceptor', () => {
  let client: HttpClient;
  let http: HttpTestingController;
  let snackBar: jasmine.SpyObj<MatSnackBar>;
  let auth: jasmine.SpyObj<AuthService>;
  let router: jasmine.SpyObj<Router>;

  beforeEach(() => {
    snackBar = jasmine.createSpyObj<MatSnackBar>('MatSnackBar', ['open']);
    auth = jasmine.createSpyObj<AuthService>('AuthService', ['isAuthenticated', 'logout']);
    router = jasmine.createSpyObj<Router>('Router', ['navigate']);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([errorInterceptor])),
        provideHttpClientTesting(),
        { provide: MatSnackBar, useValue: snackBar },
        { provide: AuthService, useValue: auth },
        { provide: Router, useValue: router },
      ],
    });
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('centraliza o feedback amigável para HTTP 503', () => {
    spyOn(Date, 'now').and.returnValue(10_000);
    client.get('/unavailable').subscribe({ error: () => undefined });

    http.expectOne('/unavailable').flush({}, { status: 503, statusText: 'Unavailable' });

    expect(snackBar.open).toHaveBeenCalledOnceWith(
      'Serviço temporariamente indisponível. Aguarde alguns instantes e tente novamente.',
      'Fechar',
      { duration: 6000 },
    );
  });

  it('encerra a sessão autenticada ao receber HTTP 401', () => {
    auth.isAuthenticated.and.returnValue(true);
    client.get('/protected').subscribe({ error: () => undefined });

    http.expectOne('/protected').flush({}, { status: 401, statusText: 'Unauthorized' });

    expect(auth.logout).toHaveBeenCalled();
    expect(router.navigate).toHaveBeenCalledWith(['/login']);
  });

  it('preserva a sessão quando a resposta não é de autenticação', () => {
    auth.isAuthenticated.and.returnValue(true);
    client.get('/invalid').subscribe({ error: () => undefined });

    http.expectOne('/invalid').flush({}, { status: 400, statusText: 'Bad Request' });

    expect(auth.logout).not.toHaveBeenCalled();
    expect(snackBar.open).not.toHaveBeenCalled();
  });
});
