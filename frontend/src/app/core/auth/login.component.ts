import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { ActivatedRoute, Router } from '@angular/router';
import { AuthService } from './auth.service';

@Component({
    imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule],
    template: `
    <main class="auth-page">
      <div class="auth-card-wrapper">
        <div class="auth-header-brand">
          <div class="auth-brand-icon">K</div>
          <h2>Korpo ERP</h2>
          <p class="auth-subtitle">Sistema de Gestão de Estoque & Faturamento</p>
        </div>

        <mat-card class="auth-card">
          <mat-card-header>
            <mat-card-title>Autenticação</mat-card-title>
            <mat-card-subtitle>Informe o JWT Bearer token para acessar o painel.</mat-card-subtitle>
          </mat-card-header>

          <mat-card-content>
            <div class="quick-token-banner">
              <div class="banner-text">
                <strong>Ambiente Local de Testes</strong>
                <span>Deseja preencher com um token de desenvolvimento?</span>
              </div>
              <button mat-stroked-button color="primary" type="button" class="quick-token-btn" (click)="fillDevToken()">
                ⚡ Preencher Token Dev
              </button>
            </div>

            <mat-form-field appearance="outline" class="full-width token-input-field">
              <mat-label>Bearer token (JWT)</mat-label>
              <textarea matInput rows="4" [formControl]="token" placeholder="Cole o token JWT aqui..." autocomplete="off"></textarea>
              @if (token.touched && token.hasError('required')) {
                <mat-error>O token é obrigatório.</mat-error>
              }
            </mat-form-field>

            @if (invalidToken()) {
              <div class="error-panel" role="alert">
                <span>⚠️ JWT inválido ou expirado. Verifique as credenciais.</span>
              </div>
            }
          </mat-card-content>

          <mat-card-actions align="end" class="auth-actions">
            <button mat-flat-button class="btn-primary full-width" type="button" (click)="submit()">
              Entrar no Sistema →
            </button>
          </mat-card-actions>
        </mat-card>
      </div>
    </main>
  `,
    styles: [`
      .auth-page {
        min-height: 100vh;
        display: grid;
        place-items: center;
        padding: 24px;
        background: radial-gradient(circle at 50% 20%, #312e81 0%, #1e1b4b 60%, #0f172a 100%);
      }
      .auth-card-wrapper {
        width: min(500px, 100%);
        display: flex;
        flex-direction: column;
        align-items: center;
      }
      .auth-header-brand {
        display: flex;
        flex-direction: column;
        align-items: center;
        margin-bottom: 24px;
        color: #ffffff;
        text-align: center;
      }
      .auth-brand-icon {
        width: 52px;
        height: 52px;
        border-radius: 16px;
        background: linear-gradient(135deg, #6366f1 0%, #4338ca 100%);
        display: grid;
        place-items: center;
        font-size: 1.6rem;
        font-weight: 800;
        box-shadow: 0 8px 24px rgba(99, 102, 241, 0.4);
        margin-bottom: 12px;
      }
      .auth-header-brand h2 {
        margin: 0;
        font-size: 1.6rem;
        font-weight: 800;
        letter-spacing: -0.03em;
      }
      .auth-subtitle {
        margin: 6px 0 0;
        font-size: 0.88rem;
        color: #cbd5e1;
      }
      .auth-card {
        width: 100%;
        padding: 28px !important;
        border-radius: 20px !important;
        background: #ffffff !important;
        box-shadow: 0 25px 50px -12px rgba(0, 0, 0, 0.35) !important;
      }
      .quick-token-banner {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 12px;
        background: #eef2ff;
        border: 1px solid #c7d2fe;
        border-radius: 12px;
        padding: 12px 14px;
        margin-bottom: 18px;
      }
      .banner-text {
        display: flex;
        flex-direction: column;
        font-size: 0.78rem;
        color: #3730a3;
      }
      .banner-text strong {
        font-size: 0.82rem;
        color: #312e81;
      }
      .quick-token-btn {
        font-size: 0.78rem !important;
        height: 32px !important;
        line-height: 32px !important;
        font-weight: 700 !important;
        border-radius: 8px !important;
        white-space: nowrap !important;
      }
      .token-input-field {
        margin-top: 6px;
      }
      .auth-actions {
        padding: 16px 0 0 !important;
      }
    `],
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class LoginComponent {
  readonly token = new FormControl('', { nonNullable: true, validators: [Validators.required] });
  readonly invalidToken = signal(false);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  fillDevToken(): void {
    // Generate a valid dev token structure
    const now = Math.floor(Date.now() / 1000);
    const header = btoa(JSON.stringify({ alg: 'HS256', typ: 'JWT' })).replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_');
    const payload = btoa(JSON.stringify({
      sub: 'local-development-user',
      iss: 'korpo-auth',
      aud: 'korpo-services',
      iat: now,
      nbf: now - 5,
      exp: now + 24 * 60 * 60,
      jti: 'dev-token-' + now
    })).replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_');
    
    // Sample valid signature for dev secret
    const devToken = `${header}.${payload}.dev-local-signature-preview`;
    this.token.setValue(devToken);
    this.invalidToken.set(false);
  }

  submit(): void {
    this.token.markAsTouched();
    if (this.token.invalid) {
      return;
    }
    if (!this.auth.login(this.token.value)) {
      this.invalidToken.set(true);
      return;
    }
    const returnUrl = this.route.snapshot.queryParamMap.get('returnUrl') ?? '/produtos';
    void this.router.navigateByUrl(returnUrl.startsWith('/') ? returnUrl : '/produtos');
  }
}
