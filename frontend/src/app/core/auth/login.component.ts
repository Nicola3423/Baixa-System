import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { FormControl, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { ActivatedRoute, Router } from '@angular/router';
import { environment } from '../../../environments/environment';
import { AuthService } from './auth.service';

@Component({
  imports: [ReactiveFormsModule, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule],
  template: `
    <main class="auth-page">
      <div class="auth-card-wrapper">
        <div class="auth-header-brand">
          <div class="auth-brand-icon" aria-hidden="true">K</div>
          <h2>Korpo ERP</h2>
          <p class="auth-subtitle">Sistema de Gestão de Estoque &amp; Faturamento</p>
        </div>

        <mat-card class="auth-card">
          <mat-card-header>
            <mat-card-title>Autenticação</mat-card-title>
            <mat-card-subtitle>Informe o JWT Bearer token para acessar o painel.</mat-card-subtitle>
          </mat-card-header>

          <mat-card-content>
            @if (devTokenAvailable) {
              <div class="quick-token-banner">
                <div class="banner-text">
                  <strong>Ambiente Local de Testes</strong>
                  <span>Assina um JWT HS256 válido para o segredo padrão do Compose.</span>
                </div>
                <button
                  mat-stroked-button
                  color="primary"
                  type="button"
                  class="quick-token-btn"
                  [disabled]="generatingDevToken()"
                  (click)="fillDevToken()">
                  {{ generatingDevToken() ? 'Gerando…' : 'Preencher Token Dev' }}
                </button>
              </div>
            }

            <mat-form-field appearance="outline" class="full-width token-input-field">
              <mat-label>Bearer token (JWT)</mat-label>
              <textarea matInput rows="4" [formControl]="token" placeholder="Cole o token JWT aqui..." autocomplete="off"></textarea>
              @if (token.touched && token.hasError('required')) {
                <mat-error>O token é obrigatório.</mat-error>
              }
            </mat-form-field>

            @if (invalidToken()) {
              <div class="error-panel" role="alert">
                <span>JWT inválido ou expirado. Verifique as credenciais.</span>
              </div>
            }

            @if (devTokenError()) {
              <div class="error-panel" role="alert">
                <span>{{ devTokenError() }}</span>
              </div>
            }
          </mat-card-content>

          <mat-card-actions align="end" class="auth-actions">
            <button mat-flat-button class="btn-primary full-width" type="button" (click)="submit()">
              Entrar no Sistema
            </button>
          </mat-card-actions>
        </mat-card>
      </div>
    </main>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LoginComponent {
  readonly devTokenAvailable = !environment.production && environment.devJwt !== null;
  readonly token = new FormControl('', { nonNullable: true, validators: [Validators.required] });
  readonly invalidToken = signal(false);
  readonly generatingDevToken = signal(false);
  readonly devTokenError = signal<string | null>(null);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  async fillDevToken(): Promise<void> {
    const devJwt = !environment.production ? environment.devJwt : null;
    if (!devJwt || this.generatingDevToken()) {
      return;
    }

    if (typeof crypto === 'undefined' || !crypto.subtle) {
      this.devTokenError.set('Web Crypto indisponível. Gere o token com tools/generate-dev-jwt.mjs.');
      return;
    }

    this.generatingDevToken.set(true);
    this.devTokenError.set(null);

    try {
      const now = Math.floor(Date.now() / 1000);
      const header = this.toBase64Url(JSON.stringify({ alg: 'HS256', typ: 'JWT' }));
      const payload = this.toBase64Url(JSON.stringify({
        sub: 'local-development-user',
        iss: devJwt.issuer,
        aud: devJwt.audience,
        iat: now,
        nbf: now - 5,
        exp: now + 2 * 60 * 60,
        jti: typeof crypto.randomUUID === 'function' ? crypto.randomUUID() : `dev-token-${now}`,
      }));

      const unsignedToken = `${header}.${payload}`;
      const encoder = new TextEncoder();
      const key = await crypto.subtle.importKey(
        'raw',
        encoder.encode(devJwt.secret),
        { name: 'HMAC', hash: 'SHA-256' },
        false,
        ['sign'],
      );
      const signatureBuffer = await crypto.subtle.sign('HMAC', key, encoder.encode(unsignedToken));
      const signature = this.bytesToBase64Url(new Uint8Array(signatureBuffer));

      this.token.setValue(`${unsignedToken}.${signature}`);
      this.invalidToken.set(false);
    } finally {
      this.generatingDevToken.set(false);
    }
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

  private toBase64Url(value: string): string {
    return this.bytesToBase64Url(new TextEncoder().encode(value));
  }

  private bytesToBase64Url(bytes: Uint8Array): string {
    let binary = '';
    for (const byte of bytes) {
      binary += String.fromCharCode(byte);
    }
    return btoa(binary).replace(/=/g, '').replace(/\+/g, '-').replace(/\//g, '_');
  }
}
