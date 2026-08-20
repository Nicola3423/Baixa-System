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
      <div><p class="eyebrow">Estoque</p><h1>Produtos</h1></div>
      <a mat-flat-button color="primary" routerLink="/produtos/novo">Novo produto</a>
    </header>

    @if (errorMessage()) { <div class="error-panel" role="alert">{{ errorMessage() }}</div> }

    <section class="scroll-panel" (scroll)="onScroll($event)" aria-label="Lista de produtos">
      <div class="data-grid product-grid grid-header" aria-hidden="true">
        <span>Código</span><span>Descrição</span><span>Saldo</span><span>Versão</span><span></span>
      </div>
      @for (produto of products(); track produto.id) {
        <article class="data-grid product-grid grid-row">
          <strong>{{ produto.codigo }}</strong>
          <span>{{ produto.descricao }}</span>
          <span>{{ produto.saldo }}</span>
          <span>v{{ produto.version }}</span>
          <a mat-button color="primary" [routerLink]="['/produtos', produto.id, 'editar']">Editar</a>
        </article>
      } @empty {
        @if (!loading()) { <p class="empty-state">Nenhum produto cadastrado.</p> }
      }
      @if (loading()) {
        <div class="inline-loading"><mat-spinner diameter="32" /><span>Carregando produtos…</span></div>
      }
      @if (!hasMore() && products().length > 0) {
        <p class="end-of-list">Fim da lista</p>
      }
    </section>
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

  // OnInit inicia o primeiro fetch somente depois que o componente e suas dependências existem.
  ngOnInit(): void {
    this.loadMore$.pipe(
      exhaustMap(() => {
        this.loading.set(true);
        this.errorMessage.set(null);
        return this.service.list(this.cursor).pipe(
          catchError((error: unknown) => {
            this.errorMessage.set(this.isServiceUnavailable(error) ? null : this.describeError(error));
            return EMPTY;
          }),
          finalize(() => this.loading.set(false)),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((page) => {
      this.products.update((current) => [...current, ...page.items]);
      this.cursor = page.nextCursor;
      this.hasMore.set(page.hasMore && !!page.nextCursor);
    });
    this.loadMore$.next();
  }

  // OnDestroy encerra automaticamente o fluxo via takeUntilDestroyed; o método documenta esse contrato.
  ngOnDestroy(): void {
    this.loadMore$.complete();
  }

  onScroll(event: Event): void {
    const element = event.currentTarget as HTMLElement;
    const nearEnd = element.scrollHeight - element.scrollTop - element.clientHeight < 160;
    if (nearEnd && this.hasMore() && !this.loading()) {
      this.loadMore$.next();
    }
  }

  private describeError(error: unknown): string {
    return error instanceof HttpErrorResponse && error.error?.detail
      ? String(error.error.detail)
      : 'Não foi possível carregar os produtos.';
  }

  private isServiceUnavailable(error: unknown): boolean {
    return error instanceof HttpErrorResponse && error.status === 503;
  }
}
