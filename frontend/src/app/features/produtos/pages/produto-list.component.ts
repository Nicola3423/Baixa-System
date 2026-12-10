import { ChangeDetectionStrategy, Component, DestroyRef, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { HttpErrorResponse } from '@angular/common/http';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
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
        <span>{{ errorMessage() }}</span>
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
            <div class="row-actions">
              <a mat-stroked-button color="primary" [routerLink]="['/produtos', produto.id, 'editar']">
                Editar
              </a>
              @if (confirmDeleteId() === produto.id) {
                <span class="confirm-delete-group">
                  <button
                    mat-flat-button
                    color="warn"
                    type="button"
                    [disabled]="deletingId() !== null"
                    (click)="confirmDelete(produto)">
                    @if (deletingId() === produto.id) {
                      <mat-spinner diameter="16" />
                    } @else {
                      Confirmar
                    }
                  </button>
                  <button
                    mat-button
                    type="button"
                    [disabled]="deletingId() !== null"
                    (click)="cancelDelete()">
                    Cancelar
                  </button>
                </span>
              } @else {
                <button
                  mat-stroked-button
                  color="warn"
                  type="button"
                  [disabled]="deletingId() !== null"
                  (click)="requestDelete(produto.id)">
                  Excluir
                </button>
              }
            </div>
          </article>
        } @empty {
          @if (!loading()) {
            <div class="empty-state">
              <div class="empty-state-icon" aria-hidden="true">📦</div>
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
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ProdutoListComponent implements OnInit, OnDestroy {
  readonly products = signal<Produto[]>([]);
  readonly loading = signal(false);
  readonly hasMore = signal(true);
  readonly errorMessage = signal<string | null>(null);
  readonly confirmDeleteId = signal<string | null>(null);
  readonly deletingId = signal<string | null>(null);
  private readonly loadMore$ = new Subject<void>();
  private readonly destroyRef = inject(DestroyRef);
  private readonly service = inject(ProdutosService);
  private readonly snackBar = inject(MatSnackBar);
  private cursor: string | null = null;

  // OnInit inicia o primeiro fetch somente depois que o componente e suas dependências existem.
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
            this.errorMessage.set(this.isServiceUnavailable(error)
              ? null
              : this.describeError(error, 'Não foi possível carregar os produtos.'));
            return EMPTY;
          }),
          finalize(() => this.loading.set(false)),
          takeUntilDestroyed(this.destroyRef),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((page) => {
      this.cursor = page.nextCursor;
      this.hasMore.set(page.hasMore && !!page.nextCursor);
      this.products.update((current) => [...current, ...page.items]);
    });

    this.loadMore$.next();
  }

  // OnDestroy encerra o fluxo de paginação e cancela requisições pendentes via takeUntilDestroyed.
  ngOnDestroy(): void {
    this.loadMore$.complete();
  }

  onScroll(event: Event): void {
    const element = (event.currentTarget ?? event.target) as HTMLElement | null;
    if (!element || !this.hasMore() || this.loading()) {
      return;
    }
    const distance = element.scrollHeight - element.scrollTop - element.clientHeight;
    if (distance < 160) {
      this.loadMore$.next();
    }
  }

  requestDelete(id: string): void {
    this.confirmDeleteId.set(id);
  }

  cancelDelete(): void {
    this.confirmDeleteId.set(null);
  }

  confirmDelete(produto: Produto): void {
    if (this.deletingId() !== null) {
      return;
    }

    this.deletingId.set(produto.id);
    this.service.delete(produto.id, produto.version).pipe(
      catchError((error: unknown) => {
        if (!this.isServiceUnavailable(error)) {
          this.snackBar.open(
            this.describeError(error, 'Não foi possível excluir o produto.'),
            'Fechar',
            { duration: 6000 },
          );
        }
        return EMPTY;
      }),
      finalize(() => {
        this.deletingId.set(null);
        this.confirmDeleteId.set(null);
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(() => {
      this.products.update((current) => current.filter((item) => item.id !== produto.id));
      this.snackBar.open(`Produto ${produto.codigo} excluído com sucesso.`, 'Fechar', { duration: 4000 });
    });
  }

  private describeError(error: unknown, fallback: string): string {
    return error instanceof HttpErrorResponse && error.error?.detail
      ? String(error.error.detail)
      : fallback;
  }

  private isServiceUnavailable(error: unknown): boolean {
    return error instanceof HttpErrorResponse && error.status === 503;
  }
}
