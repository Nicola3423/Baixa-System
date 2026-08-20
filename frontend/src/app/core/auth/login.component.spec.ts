import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { ActivatedRoute, provideRouter, Router } from '@angular/router';
import { AuthService } from './auth.service';
import { LoginComponent } from './login.component';

describe('LoginComponent', () => {
  let fixture: ComponentFixture<LoginComponent>;
  let component: LoginComponent;
  let auth: jasmine.SpyObj<AuthService>;
  let navigateByUrl: jasmine.Spy;
  let returnUrl: string | null;

  beforeEach(async () => {
    returnUrl = '/notas';
    auth = jasmine.createSpyObj<AuthService>('AuthService', ['login']);

    await TestBed.configureTestingModule({
      imports: [LoginComponent],
      providers: [
        provideRouter([]),
        provideNoopAnimations(),
        { provide: AuthService, useValue: auth },
        {
          provide: ActivatedRoute,
          useValue: {
            snapshot: {
              queryParamMap: {
                get: (key: string) => key === 'returnUrl' ? returnUrl : null,
              },
            },
          },
        },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(LoginComponent);
    component = fixture.componentInstance;
    navigateByUrl = spyOn(TestBed.inject(Router), 'navigateByUrl').and.resolveTo(true);
    fixture.detectChanges();
  });

  it('marca o token obrigatório e não autentica formulário vazio', () => {
    component.submit();

    expect(component.token.touched).toBeTrue();
    expect(auth.login).not.toHaveBeenCalled();
    expect(navigateByUrl).not.toHaveBeenCalled();
  });

  it('informa token inválido sem navegar', () => {
    auth.login.and.returnValue(false);
    component.token.setValue('invalid.jwt.token');

    component.submit();

    expect(component.invalidToken()).toBeTrue();
    expect(navigateByUrl).not.toHaveBeenCalled();
  });

  it('autentica e respeita um returnUrl interno', () => {
    auth.login.and.returnValue(true);
    component.token.setValue('valid.jwt.token');

    component.submit();

    expect(auth.login).toHaveBeenCalledWith('valid.jwt.token');
    expect(navigateByUrl).toHaveBeenCalledWith('/notas');
  });

  it('impede redirecionamento aberto e usa a rota segura padrão', () => {
    returnUrl = 'https://evil.example';
    auth.login.and.returnValue(true);
    component.token.setValue('valid.jwt.token');

    component.submit();

    expect(navigateByUrl).toHaveBeenCalledWith('/produtos');
  });

  it('usa produtos quando não há returnUrl', () => {
    returnUrl = null;
    auth.login.and.returnValue(true);
    component.token.setValue('valid.jwt.token');

    component.submit();

    expect(navigateByUrl).toHaveBeenCalledWith('/produtos');
  });
});
