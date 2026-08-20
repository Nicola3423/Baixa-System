import { HttpErrorResponse } from '@angular/common/http';
import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  OnDestroy,
  OnInit,
  ViewChild,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { MatButtonModule } from '@angular/material/button';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { RouterLink } from '@angular/router';
import { EMPTY, Subject, catchError, exhaustMap, finalize } from 'rxjs';
import { StatusBadgeComponent } from '../components/status-badge.component';
import { NotaFiscal } from '../models/nota';
import { NotasService } from '../services/notas.service';

@Component({
    imports: [RouterLink, MatButtonModule, MatProgressSpinnerModule, StatusBadgeComponent],
    template: `
    <header class="page-header">
      <div><p class="eyebrow">Faturamento</p><h1>Notas fiscais</h1></div>
      <a mat-flat-button color="primary" routerLink="/notas/nova">Emitir nota</a>
    </header>
    @if (errorMessage()) { <div class="error-panel" role="alert">{{ errorMessage() }}</div> }
    <section #listViewport class="data-list" aria-label="Lista de notas fiscais">
      <div class="data-grid note-grid grid-header" aria-hidden="true">
        <span>Número</span><span>Emissão</span><span>Itens</span><span>Status</span><span>Ação</span>
      </div>
      @for (nota of notes(); track nota.id) {
        <article class="data-grid note-grid grid-row">
          <strong>#{{ nota.numero }}</strong>
          <span>{{ formatDate(nota.createdAt) }}</span>
          <span>{{ nota.itens.length }}</span>
          <app-status-badge [status]="nota.status" />
          <button mat-flat-button color="accent" type="button"
            [disabled]="nota.status !== 'ABERTA' || printingId() !== null"
            (click)="print(nota)">
            @if (printingId() === nota.id) { <mat-spinner diameter="20" /> } @else { Imprimir }
          </button>
        </article>
      } @empty {
        @if (!loading()) { <p class="empty-state">Nenhuma nota fiscal emitida.</p> }
      }
      <div #pageSentinel class="pagination-sentinel" aria-hidden="true"></div>
      @if (loading()) { <div class="inline-loading"><mat-spinner diameter="32" /><span>Carregando notas…</span></div> }
      @if (!hasMore() && notes().length > 0) { <p class="end-of-list">Fim da lista</p> }
    </section>
  `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class NotaListComponent implements OnInit, AfterViewInit, OnDestroy {
  @ViewChild('listViewport', { static: true }) private listViewport!: ElementRef<HTMLElement>;
  @ViewChild('pageSentinel', { static: true }) private pageSentinel!: ElementRef<HTMLElement>;

  readonly notes = signal<NotaFiscal[]>([]);
  readonly loading = signal(false);
  readonly hasMore = signal(true);
  readonly printingId = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  private readonly loadMore$ = new Subject<void>();
  private readonly service = inject(NotasService);
  private readonly snackBar = inject(MatSnackBar);
  private readonly destroyRef = inject(DestroyRef);
  private cursor: string | null = null;
  private pageObserver: IntersectionObserver | null = null;
  private continuationFrame: number | null = null;

  // OnInit configura a paginação keyset; exhaustMap impede requisições concorrentes para o mesmo cursor.
  ngOnInit(): void {
    this.loadMore$.pipe(
      exhaustMap(() => {
        this.loading.set(true);
        this.errorMessage.set(null);
        return this.service.list(this.cursor).pipe(
          catchError((error: unknown) => {
            this.errorMessage.set(this.isServiceUnavailable(error)
              ? null
              : this.describeError(error, 'Não foi possível carregar as notas.'));
            return EMPTY;
          }),
          finalize(() => this.loading.set(false)),
        );
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((page) => {
      this.notes.update((current) => [...current, ...page.items]);
      this.cursor = page.nextCursor;
      this.hasMore.set(page.hasMore && !!page.nextCursor);
      this.scheduleContinuationIfNeeded();
    });
    this.requestNextPage();
  }

  // AfterViewInit é necessário porque o IntersectionObserver depende do viewport e do sentinel já renderizados.
  ngAfterViewInit(): void {
    if (typeof IntersectionObserver === 'undefined') {
      return;
    }

    this.pageObserver = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting)) {
        this.requestNextPage();
      }
    }, {
      root: this.listViewport.nativeElement,
      rootMargin: '160px 0px',
      threshold: 0,
    });
    this.pageObserver.observe(this.pageSentinel.nativeElement);
  }

  // OnDestroy encerra RxJS, observer e frame pendente para não reter elementos da tela após a navegação.
  ngOnDestroy(): void {
    this.loadMore$.complete();
    this.pageObserver?.disconnect();
    if (this.continuationFrame !== null) {
      cancelAnimationFrame(this.continuationFrame);
    }
  }

  print(nota: NotaFiscal): void {
    if (nota.status !== 'ABERTA') {
      this.snackBar.open('Somente notas abertas podem ser impressas.', 'Fechar', { duration: 4000 });
      return;
    }
    const idempotencyKey = crypto.randomUUID();
    this.printingId.set(nota.id);
    this.service.print(nota.id, idempotencyKey).pipe(
      catchError((error: unknown) => {
        // O interceptor global é o único responsável pelo feedback de 503, evitando dois SnackBars.
        if (!this.isServiceUnavailable(error)) {
          this.snackBar.open(this.describeError(error, 'Não foi possível imprimir a nota.'), 'Fechar', { duration: 6000 });
        }
        return EMPTY;
      }),
      finalize(() => this.printingId.set(null)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((result) => {
      this.notes.update((current) => current.map((item) => item.id === result.id
        ? { ...item, status: result.status, fechadaAt: result.fechadaAt }
        : item));
      this.snackBar.open(`Nota #${result.numero} impressa com sucesso.`, 'Fechar', { duration: 4500 });
    });
  }

  formatDate(value: string): string {
    return new Intl.DateTimeFormat('pt-BR', { dateStyle: 'short', timeStyle: 'short' }).format(new Date(value));
  }

  private describeError(error: unknown, fallback: string): string {
    return error instanceof HttpErrorResponse && error.error?.detail ? String(error.error.detail) : fallback;
  }

  private isServiceUnavailable(error: unknown): boolean {
    return error instanceof HttpErrorResponse && error.status === 503;
  }

  private requestNextPage(): void {
    if (this.hasMore() && !this.loading()) {
      this.loadMore$.next();
    }
  }

  private scheduleContinuationIfNeeded(): void {
    if (!this.hasMore() || typeof requestAnimationFrame === 'undefined') {
      return;
    }

    this.continuationFrame = requestAnimationFrame(() => {
      this.continuationFrame = null;
      const viewportBottom = this.listViewport.nativeElement.getBoundingClientRect().bottom;
      const sentinelTop = this.pageSentinel.nativeElement.getBoundingClientRect().top;
      if (sentinelTop <= viewportBottom + 160) {
        this.requestNextPage();
      }
    });
  }
}
