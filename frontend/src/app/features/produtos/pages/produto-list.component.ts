import { ChangeDetectionStrategy, Component, DestroyRef, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { RouterLink } from '@angular/router';
import { EMPTY, Subject, catchError, exhaustMap, finalize } from 'rxjs';
import { Produto } from '../models/produto';
import { ProdutosService } from '../services/produtos.service';

@Component({
    imports: [RouterLink, MatButtonModule, MatCardModule, MatProgressSpinnerModule],
    template: `
    <header class="page-header">
      <div class="header-title-group">
        <p class="eyebrow">Gestão de Estoque</p>
        <h1>Catálogo de Produtos</h1>
      </div>
      <div class="header-actions">
        <a mat-flat-button class="btn-primary" routerLink="/produtos/novo">
          <span>+ Novo Produto</span>
        </a>
      </div>
    </header>

    @if (errorMessage()) {
      <div class="error-panel" role="alert">
        <span>⚠️ {{ errorMessage() }}</span>
      </div>
    }

    <div class="data-card">
      <section class="data-list-container" (scroll)="onScroll($event)" aria-label="Lista de produtos">
        <div class="data-grid product-grid grid-header" aria-hidden="true">
          <span>Código</span>
          <span>Descrição</span>
          <span>Saldo em Estoque</span>
          <span>Versão</span>
          <span style="text-align: right;">Ações</span>
        </div>

        @for (produto of products(); track produto.id) {
          <article class="data-grid product-grid grid-row">
            <div>
              <span class="item-code">{{ produto.codigo }}</span>
            </div>
            <div>
              <strong style="color: var(--slate-800); font-size: 0.95rem;">{{ produto.descricao }}</strong>
            </div>
            <div>
              <span class="stock-badge"
                [class.stock-high]="produto.saldo > 10"
                [class.stock-low]="produto.saldo > 0 && produto.saldo <= 10"
                [class.stock-empty]="produto.saldo === 0">
                ● {{ produto.saldo }} un
              </span>
            </div>
            <div>
              <span class="version-tag">v{{ produto.version }}</span>
            </div>
            <div style="text-align: right;">
              <a mat-stroked-button color="primary" [routerLink]="['/produtos', produto.id, 'editar']">
                Editar
              </a>
            </div>
          </article>
        } @empty {
          @if (!loading()) {
            <div class="empty-state">
              <div class="empty-state-icon">📦</div>
              <h3>Nenhum produto cadastrado</h3>
              <p>Comece adicionando seu primeiro produto ao estoque.</p>
              <a mat-flat-button class="btn-primary" routerLink="/produtos/novo">+ Adicionar Produto</a>
            </div>
          }
        }

        @if (loading()) {
          <div class="inline-loading">
            <mat-spinner diameter="28" />
            <span>Carregando produtos…</span>
          </div>
        }

        @if (!hasMore() && products().length > 0) {
          <p class="end-of-list">Todos os produtos foram carregados</p>
        }
      </section>
    </div>
  `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class ProdutoListComponent implements OnInit, OnDestroy {
  readonly products = signal<Produto[]>([]);
  readonly loading = signal(false);
  readonly hasMore = signal(true);
  readonly errorMessage = signal<string | null>(null);
  private readonly loadMore$ = new Subject<void>();
  private readonly destroyRef = inject(DestroyRef);
  private readonly service = inject(ProdutosService);
  private cursor: string | null = null;

  ngOnInit(): void {
    this.loadMore$.pipe(
      exhaustMap(() => {
        if (!this.hasMore() || this.loading()) {
          return EMPTY;
        }
        this.loading.set(true);
        this.errorMessage.set(null);
        return this.service.list(this.cursor).pipe(
          catchError((error: unknown) => {
            this.errorMessage.set(this.describeError(error));
            return EMPTY;
          }),
          finalize(() => this.loading.set(false)),
          takeUntilDestroyed(this.destroyRef),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((page) => {
      this.cursor = page.nextCursor;
      this.hasMore.set(page.hasMore);
      this.products.update((current) => [...current, ...page.items]);
    });

    this.loadMore$.next();
  }

  ngOnDestroy(): void {
    this.loadMore$.complete();
  }

  onScroll(event: Event): void {
    const target = event.target as HTMLElement | null;
    if (!target || !this.hasMore() || this.loading()) {
      return;
    }
    const distance = target.scrollHeight - target.scrollTop - target.clientHeight;
    if (distance < 200) {
      this.loadMore$.next();
    }
  }

  private describeError(error: unknown): string {
    return error instanceof HttpErrorResponse && error.error?.detail
      ? String(error.error.detail)
      : 'Não foi possível carregar a lista de produtos.';
  }
}
