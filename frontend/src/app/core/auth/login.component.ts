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
      <mat-card class="auth-card">
        <mat-card-header>
          <mat-card-title>Acessar o sistema</mat-card-title>
          <mat-card-subtitle>Informe o JWT fornecido para o desafio.</mat-card-subtitle>
        </mat-card-header>
        <mat-card-content>
          <mat-form-field appearance="outline" class="full-width">
            <mat-label>Bearer token</mat-label>
            <textarea matInput rows="5" [formControl]="token" autocomplete="off"></textarea>
            @if (token.touched && token.hasError('required')) {
              <mat-error>O token é obrigatório.</mat-error>
            }
          </mat-form-field>
          @if (invalidToken()) {
            <p class="form-error" role="alert">JWT inválido ou expirado.</p>
          }
        </mat-card-content>
        <mat-card-actions align="end">
          <button mat-flat-button color="primary" type="button" (click)="submit()">Entrar</button>
        </mat-card-actions>
      </mat-card>
    </main>
  `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class LoginComponent {
  readonly token = new FormControl('', { nonNullable: true, validators: [Validators.required] });
  readonly invalidToken = signal(false);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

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
