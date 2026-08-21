import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatToolbarModule } from '@angular/material/toolbar';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';

@Component({
    selector: 'app-shell',
    imports: [MatToolbarModule, MatButtonModule, RouterLink, RouterLinkActive, RouterOutlet],
    template: `
    <header class="app-toolbar">
      <div class="brand-wrapper" routerLink="/produtos">
        <div class="brand-icon" aria-hidden="true">K</div>
        <div class="brand-text">
          <span class="brand-title">Korpo ERP</span>
        </div>
      </div>

      <nav class="nav-links" aria-label="Navegação principal">
        <a class="nav-link" routerLink="/produtos" routerLinkActive="active">
          <span>📦 Produtos</span>
        </a>
        <a class="nav-link" routerLink="/notas" routerLinkActive="active">
          <span>📄 Notas Fiscais</span>
        </a>
      </nav>

      <span class="spacer"></span>

      <div class="user-actions">
        <button mat-button class="logout-button" type="button" (click)="logout()">
          <span>Sair</span>
        </button>
      </div>
    </header>

    <main class="page-shell">
      <router-outlet />
    </main>
  `,
    styles: [`
      .app-toolbar {
        display: flex;
        align-items: center;
      }
      .brand-text {
        display: flex;
        flex-direction: column;
      }
    `],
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
