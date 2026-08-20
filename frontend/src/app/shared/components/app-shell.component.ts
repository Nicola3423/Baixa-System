import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatToolbarModule } from '@angular/material/toolbar';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';

@Component({
    selector: 'app-shell',
    imports: [MatToolbarModule, MatButtonModule, RouterLink, RouterLinkActive, RouterOutlet],
    template: `
    <mat-toolbar color="primary" class="app-toolbar">
      <a class="brand" routerLink="/">Korpo NF</a>
      <nav aria-label="Navegação principal">
        <a mat-button routerLink="/produtos" routerLinkActive="active">Produtos</a>
        <a mat-button routerLink="/notas" routerLinkActive="active">Notas fiscais</a>
      </nav>
      <span class="spacer"></span>
      <button mat-button type="button" (click)="logout()">Sair</button>
    </mat-toolbar>
    <main class="page-shell">
      <router-outlet />
    </main>
  `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class AppShellComponent {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  logout(): void {
    this.auth.logout();
    void this.router.navigate(['/login']);
  }
}
