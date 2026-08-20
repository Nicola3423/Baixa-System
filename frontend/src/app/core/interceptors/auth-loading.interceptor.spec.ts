import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from '../auth/auth.service';
import { LoadingService } from '../services/loading.service';
import { authLoadingInterceptor } from './auth-loading.interceptor';

describe('authLoadingInterceptor', () => {
  let client: HttpClient;
  let http: HttpTestingController;
  let loading: LoadingService;
  let auth: jasmine.SpyObj<AuthService>;

  beforeEach(() => {
    auth = jasmine.createSpyObj<AuthService>('AuthService', ['token']);
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authLoadingInterceptor])),
        provideHttpClientTesting(),
        LoadingService,
        { provide: AuthService, useValue: auth },
      ],
    });
    client = TestBed.inject(HttpClient);
    http = TestBed.inject(HttpTestingController);
    loading = TestBed.inject(LoadingService);
  });

  afterEach(() => http.verify());

  it('anexa JWT e correlation ID e equilibra o loading no sucesso', () => {
    auth.token.and.returnValue('jwt-value');

    client.get('/resource').subscribe();
    expect(loading.isLoading()).toBeTrue();

    const request = http.expectOne('/resource');
    expect(request.request.headers.get('Authorization')).toBe('Bearer jwt-value');
    expect(request.request.headers.get('X-Correlation-ID')).toMatch(/^[0-9a-f-]{36}$/i);
    request.flush({ ok: true });

    expect(loading.isLoading()).toBeFalse();
  });

  it('omite Authorization sem token e encerra loading também no erro', () => {
    auth.token.and.returnValue(null);

    client.get('/public').subscribe({ error: () => undefined });
    const request = http.expectOne('/public');
    expect(request.request.headers.has('Authorization')).toBeFalse();
    request.flush({}, { status: 500, statusText: 'Failure' });

    expect(loading.isLoading()).toBeFalse();
  });
});
