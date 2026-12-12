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
import { EMPTY, Observable, Subject, catchError, exhaustMap, finalize, of, switchMap } from 'rxjs';
import { StatusBadgeComponent } from '../components/status-badge.component';
import { NotaFiscal, StatusImpressaoNota } from '../models/nota';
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
        <span>{{ errorMessage() }}</span>
      </div>
    }

    <div class="data-card">
      <section #listViewport class="data-list-container" aria-label="Lista de notas fiscais">
        <div class="data-grid note-grid grid-header" aria-hidden="true">
          <span>Nº da Nota</span>
          <span>Data de Emissão</span>
          <span>Itens</span>
          <span>Status</span>
          <span style="text-align: right;">Ações</span>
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
              <button
                mat-button
                type="button"
                class="version-tag"
                [attr.aria-expanded]="expandedNoteId() === nota.id"
                (click)="toggleDetails(nota.id)">
                {{ nota.itens.length }} {{ nota.itens.length === 1 ? 'item' : 'itens' }}
                {{ expandedNoteId() === nota.id ? '▲' : '▼' }}
              </button>
            </div>
            <div>
              <app-status-badge [status]="nota.status" />
            </div>
            <div class="row-actions">
              @if (nota.status === 'ABERTA') {
                <a mat-stroked-button color="primary" [routerLink]="['/notas', nota.id, 'editar']">
                  Editar
                </a>
                @if (confirmDeleteId() === nota.id) {
                  <span class="confirm-delete-group">
                    <button
                      mat-flat-button
                      color="warn"
                      type="button"
                      [disabled]="deletingId() !== null || printingId() !== null"
                      (click)="confirmDelete(nota)">
                      @if (deletingId() === nota.id) {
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
                    [disabled]="deletingId() !== null || printingId() !== null"
                    (click)="requestDelete(nota.id)">
                    Excluir
                  </button>
                }
              }

              <button mat-flat-button
                [style.background]="nota.status === 'ABERTA' ? 'linear-gradient(135deg, #10b981 0%, #059669 100%)' : '#e2e8f0'"
                [style.color]="nota.status === 'ABERTA' ? '#ffffff' : '#64748b'"
                style="font-weight: 600; border-radius: 8px;"
                type="button"
                [disabled]="nota.status !== 'ABERTA' || printingId() !== null || deletingId() !== null"
                (click)="print(nota)">
                @if (printingId() === nota.id) {
                  <mat-spinner diameter="18" style="display: inline-block; margin-right: 6px;" />
                  <span>Imprimindo…</span>
                } @else {
                  <span>{{ nota.status === 'ABERTA' ? 'Imprimir & Baixar' : 'Concluída' }}</span>
                }
              </button>
            </div>
          </article>

          @if (expandedNoteId() === nota.id) {
            <div class="note-detail-row" role="region" [attr.aria-label]="'Detalhes da nota #' + nota.numero">
              <div class="note-detail-meta">
                <span><strong>Emissão:</strong> {{ formatDate(nota.createdAt) }}</span>
                <span><strong>Atualização:</strong> {{ formatDate(nota.updatedAt) }}</span>
                @if (nota.fechadaAt) {
                  <span><strong>Fechada em:</strong> {{ formatDate(nota.fechadaAt) }}</span>
                }
              </div>
              @if (nota.itens.length > 0) {
                <ul class="note-detail-list">
                  @for (item of nota.itens; track item.id) {
                    <li class="note-detail-item">
                      <span>
                        <span class="item-code">{{ item.produtoCodigo }}</span>
                        <strong style="margin-left: 8px;">{{ item.produtoDescricao }}</strong>
                      </span>
                      <span class="version-tag">{{ item.quantidade }} un</span>
                    </li>
                  }
                </ul>
              } @else {
                <p style="margin: 0; color: var(--slate-500); font-size: 0.85rem;">Nenhum item registrado nesta nota.</p>
              }
            </div>
          }
        } @empty {
          @if (!loading()) {
            <div class="empty-state">
              <div class="empty-state-icon" aria-hidden="true">📄</div>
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
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NotaListComponent implements OnInit, AfterViewInit, OnDestroy {
  @ViewChild('listViewport', { static: true }) private listViewport!: ElementRef<HTMLElement>;
  @ViewChild('pageSentinel', { static: true }) private pageSentinel!: ElementRef<HTMLElement>;

  readonly notes = signal<NotaFiscal[]>([]);
  readonly loading = signal(false);
  readonly hasMore = signal(true);
  readonly printingId = signal<string | null>(null);
  readonly deletingId = signal<string | null>(null);
  readonly confirmDeleteId = signal<string | null>(null);
  readonly expandedNoteId = signal<string | null>(null);
  readonly errorMessage = signal<string | null>(null);
  private readonly loadMore$ = new Subject<void>();
  private readonly destroyRef = inject(DestroyRef);
  private readonly service = inject(NotasService);
  private readonly snackBar = inject(MatSnackBar);
  private cursor: string | null = null;
  private pageObserver: IntersectionObserver | null = null;
  private continuationFrame: number | null = null;

  // OnInit configura a paginação keyset; exhaustMap impede requisições concorrentes para o mesmo cursor.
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
              : this.describeError(error, 'Não foi possível carregar as notas.'));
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
      this.notes.update((current) => [...current, ...page.items]);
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

  toggleDetails(id: string): void {
    this.expandedNoteId.update((current) => current === id ? null : id);
  }

  requestDelete(id: string): void {
    this.confirmDeleteId.set(id);
  }

  cancelDelete(): void {
    this.confirmDeleteId.set(null);
  }

  confirmDelete(nota: NotaFiscal): void {
    if (nota.status !== 'ABERTA') {
      this.snackBar.open('Somente notas abertas podem ser excluídas.', 'Fechar', { duration: 4000 });
      this.confirmDeleteId.set(null);
      return;
    }
    if (this.deletingId() !== null || this.printingId() !== null) {
      return;
    }

    this.deletingId.set(nota.id);
    this.service.delete(nota.id).pipe(
      catchError((error: unknown) => {
        if (!this.isServiceUnavailable(error)) {
          this.snackBar.open(
            this.describeError(error, 'Não foi possível excluir a nota.'),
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
      this.notes.update((current) => current.filter((item) => item.id !== nota.id));
      if (this.expandedNoteId() === nota.id) {
        this.expandedNoteId.set(null);
      }
      this.snackBar.open(`Nota #${nota.numero} excluída com sucesso.`, 'Fechar', { duration: 4000 });
    });
  }

  print(nota: NotaFiscal): void {
    if (nota.status !== 'ABERTA') {
      this.snackBar.open('Somente notas abertas podem ser impressas.', 'Fechar', { duration: 4000 });
      return;
    }
    if (this.printingId() !== null || this.deletingId() !== null) {
      return;
    }
    const idempotencyKey = crypto.randomUUID();

    this.printingId.set(nota.id);
    this.service.print(nota.id, idempotencyKey).pipe(
      switchMap((accepted): Observable<StatusImpressaoNota> => {
        if (accepted.status === 'FECHADA') {
          return of({
            notaId: accepted.notaId,
            numero: accepted.numero,
            statusNota: 'FECHADA',
            statusImpressao: 'CONCLUIDA',
            fechadaAt: accepted.fechadaAt,
            erroCodigo: null,
            erroMensagem: null,
          });
        }
        return this.service.waitForPrintCompletion(accepted.notaId);
      }),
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
      if (result.statusImpressao === 'CONCLUIDA') {
        this.notes.update((current) => current.map((item) => item.id === result.notaId
          ? { ...item, status: 'FECHADA', fechadaAt: result.fechadaAt }
          : item));
        this.snackBar.open(`Nota #${result.numero} impressa e estoque debitado com sucesso.`, 'Fechar', { duration: 4500 });
        return;
      }

      if (result.statusImpressao === 'FALHA') {
        this.snackBar.open(
          result.erroMensagem ?? 'A baixa de estoque foi rejeitada.',
          'Fechar',
          { duration: 6000 },
        );
        return;
      }

      this.snackBar.open(
        `Impressão da nota #${result.numero} em processamento assíncrono via RabbitMQ.`,
        'Fechar',
        { duration: 5000 },
      );
    });
  }

  formatDate(value: string): string {
    const date = new Date(value);
    return isNaN(date.getTime())
      ? value
      : new Intl.DateTimeFormat('pt-BR', { dateStyle: 'short', timeStyle: 'short' }).format(date);
  }

  private describeError(error: unknown, fallback: string): string {
    return error instanceof HttpErrorResponse && error.error?.detail
      ? String(error.error.detail)
      : fallback;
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
