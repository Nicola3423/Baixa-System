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
      <div class="header-title-group">
        <p class="eyebrow">Faturamento</p>
        <h1>Notas Fiscais</h1>
      </div>
      <div class="header-actions">
        <a mat-flat-button class="btn-primary" routerLink="/notas/nova">
          <span>+ Emitir Nota Fiscal</span>
        </a>
      </div>
    </header>

    @if (errorMessage()) {
      <div class="error-panel" role="alert">
        <span>⚠️ {{ errorMessage() }}</span>
      </div>
    }

    <div class="data-card">
      <section #listViewport class="data-list-container" aria-label="Lista de notas fiscais">
        <div class="data-grid note-grid grid-header" aria-hidden="true">
          <span>Nº da Nota</span>
          <span>Data de Emissão</span>
          <span>Itens</span>
          <span>Status</span>
          <span style="text-align: right;">Ação</span>
        </div>

        @for (nota of notes(); track nota.id) {
          <article class="data-grid note-grid grid-row">
            <div>
              <strong style="color: var(--primary-700); font-size: 1rem;">#{{ nota.numero }}</strong>
            </div>
            <div>
              <span style="color: var(--slate-600); font-size: 0.9rem;">{{ formatDate(nota.createdAt) }}</span>
            </div>
            <div>
              <span class="version-tag">{{ nota.itens.length }} {{ nota.itens.length === 1 ? 'item' : 'itens' }}</span>
            </div>
            <div>
              <app-status-badge [status]="nota.status" />
            </div>
            <div style="text-align: right;">
              <button mat-flat-button
                [style.background]="nota.status === 'ABERTA' ? 'linear-gradient(135deg, #10b981 0%, #059669 100%)' : '#e2e8f0'"
                [style.color]="nota.status === 'ABERTA' ? '#ffffff' : '#64748b'"
                style="font-weight: 600; border-radius: 8px;"
                type="button"
                [disabled]="nota.status !== 'ABERTA' || printingId() !== null"
                (click)="print(nota)">
                @if (printingId() === nota.id) {
                  <mat-spinner diameter="18" style="display: inline-block; margin-right: 6px;" />
                  <span>Imprimindo…</span>
                } @else {
                  <span>{{ nota.status === 'ABERTA' ? '🖨️ Imprimir & Baixar' : '✓ Concluída' }}</span>
                }
              </button>
            </div>
          </article>
        } @empty {
          @if (!loading()) {
            <div class="empty-state">
              <div class="empty-state-icon">📄</div>
              <h3>Nenhuma nota fiscal emitida</h3>
              <p>Emita a primeira nota fiscal para movimentar o faturamento e estoque.</p>
              <a mat-flat-button class="btn-primary" routerLink="/notas/nova">+ Emitir Primeira Nota</a>
            </div>
          }
        }

        <div #pageSentinel class="pagination-sentinel" aria-hidden="true"></div>

        @if (loading()) {
          <div class="inline-loading">
            <mat-spinner diameter="28" />
            <span>Carregando notas fiscais…</span>
          </div>
        }

        @if (!hasMore() && notes().length > 0) {
          <p class="end-of-list">Todas as notas fiscais foram carregadas</p>
        }
      </section>
    </div>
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
  private readonly destroyRef = inject(DestroyRef);
  private readonly service = inject(NotasService);
  private readonly snackBar = inject(MatSnackBar);
  private cursor: string | null = null;
  private observer: IntersectionObserver | null = null;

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
      this.notes.update((current) => [...current, ...page.items]);
    });

    this.loadMore$.next();
  }

  ngAfterViewInit(): void {
    if (typeof IntersectionObserver === 'undefined') {
      return;
    }
    this.observer = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting) && this.hasMore() && !this.loading()) {
        this.loadMore$.next();
      }
    }, {
      root: this.listViewport.nativeElement,
      rootMargin: '160px',
    });
    this.observer.observe(this.pageSentinel.nativeElement);
  }

  ngOnDestroy(): void {
    this.observer?.disconnect();
    this.loadMore$.complete();
  }

  print(nota: NotaFiscal): void {
    if (this.printingId() !== null) {
      return;
    }
    const idempotencyKey = typeof crypto !== 'undefined' && crypto.randomUUID
      ? crypto.randomUUID()
      : `print-${nota.id}-${Date.now()}`;

    this.printingId.set(nota.id);
    this.service.print(nota.id, idempotencyKey).pipe(
      finalize(() => this.printingId.set(null)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: (response) => {
        this.notes.update((current) =>
          current.map((item) => item.id === nota.id ? { ...item, status: 'FECHADA', fechadaAt: response.fechadaAt } : item)
        );
        this.snackBar.open(`Nota #${nota.numero} impressa e estoque debitado com sucesso.`, 'Fechar', { duration: 4000 });
      },
      error: (error: unknown) => {
        const detail = error instanceof HttpErrorResponse && error.error?.detail
          ? String(error.error.detail)
          : 'Não foi possível imprimir a nota fiscal.';
        this.snackBar.open(detail, 'Fechar', { duration: 5000 });
      },
    });
  }

  formatDate(iso: string): string {
    const date = new Date(iso);
    return isNaN(date.getTime()) ? iso : date.toLocaleString('pt-BR', { dateStyle: 'short', timeStyle: 'short' });
  }

  private describeError(error: unknown): string {
    return error instanceof HttpErrorResponse && error.error?.detail
      ? String(error.error.detail)
      : 'Não foi possível carregar as notas fiscais.';
  }
}
