import { HttpErrorResponse } from '@angular/common/http';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatSnackBar } from '@angular/material/snack-bar';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { NotaFiscal, NotaPage } from '../models/nota';
import { NotasService } from '../services/notas.service';
import { NotaListComponent } from './nota-list.component';

const openNote: NotaFiscal = {
  id: 'note-1',
  numero: 1,
  status: 'ABERTA',
  itens: [],
  createdAt: '2026-08-16T10:00:00Z',
  updatedAt: '2026-08-16T10:00:00Z',
  fechadaAt: null,
};

class IntersectionObserverStub {
  static latest: IntersectionObserverStub;
  readonly root: Element | Document | null;
  readonly rootMargin: string;
  readonly thresholds = [0];
  observed: Element | null = null;
  disconnected = false;

  constructor(
    private readonly callback: IntersectionObserverCallback,
    options?: IntersectionObserverInit,
  ) {
    this.root = options?.root ?? null;
    this.rootMargin = options?.rootMargin ?? '0px';
    IntersectionObserverStub.latest = this;
  }

  observe(target: Element): void { this.observed = target; }
  unobserve(): void { this.observed = null; }
  disconnect(): void { this.disconnected = true; }
  takeRecords(): IntersectionObserverEntry[] { return []; }

  trigger(isIntersecting: boolean): void {
    this.callback([{ isIntersecting } as IntersectionObserverEntry], this as unknown as IntersectionObserver);
  }
}

describe('NotaListComponent', () => {
  let fixture: ComponentFixture<NotaListComponent>;
  let component: NotaListComponent;
  let notas: jasmine.SpyObj<NotasService>;
  let snackBar: jasmine.SpyObj<MatSnackBar>;
  let originalObserver: typeof IntersectionObserver;

  beforeEach(async () => {
    originalObserver = window.IntersectionObserver;
    Object.defineProperty(window, 'IntersectionObserver', { configurable: true, writable: true, value: IntersectionObserverStub });
    spyOn(window, 'requestAnimationFrame').and.returnValue(99);
    spyOn(window, 'cancelAnimationFrame');
    notas = jasmine.createSpyObj<NotasService>('NotasService', ['list', 'print', 'waitForPrintCompletion', 'delete']);
    snackBar = jasmine.createSpyObj<MatSnackBar>('MatSnackBar', ['open']);

    await TestBed.configureTestingModule({
      imports: [NotaListComponent],
      providers: [
        provideRouter([]),
        provideNoopAnimations(),
        { provide: NotasService, useValue: notas },
        { provide: MatSnackBar, useValue: snackBar },
      ],
    }).compileComponents();
  });

  afterEach(() => {
    fixture?.destroy();
    Object.defineProperty(window, 'IntersectionObserver', { configurable: true, writable: true, value: originalObserver });
  });

  it('carrega páginas sucessivas pelo sentinel criado no AfterViewInit', () => {
    const first: NotaPage = { items: [openNote], nextCursor: 'cursor-2', hasMore: true };
    const secondNote = { ...openNote, id: 'note-2', numero: 2 };
    const second: NotaPage = { items: [secondNote], nextCursor: null, hasMore: false };
    notas.list.and.returnValues(of(first), of(second));

    createComponent();
    expect(notas.list).toHaveBeenCalledOnceWith(null);
    expect(IntersectionObserverStub.latest.root).not.toBeNull();
    expect(IntersectionObserverStub.latest.observed).not.toBeNull();

    IntersectionObserverStub.latest.trigger(true);

    expect(notas.list).toHaveBeenCalledWith('cursor-2');
    expect(component.notes()).toEqual([openNote, secondNote]);
    expect(component.hasMore()).toBeFalse();
  });

  it('desconecta o observer e cancela o frame no OnDestroy', () => {
    notas.list.and.returnValue(of({ items: [openNote], nextCursor: 'next', hasMore: true }));
    createComponent();
    const observer = IntersectionObserverStub.latest;

    fixture.destroy();

    expect(observer.disconnected).toBeTrue();
    expect(window.cancelAnimationFrame).toHaveBeenCalledWith(99);
  });

  it('continua carregando enquanto o sentinel ainda cabe no viewport', () => {
    let frameCallback: FrameRequestCallback | undefined;
    (window.requestAnimationFrame as jasmine.Spy).and.callFake((callback: FrameRequestCallback) => {
      frameCallback = callback;
      return 99;
    });
    const secondNote = { ...openNote, id: 'note-2', numero: 2 };
    notas.list.and.returnValues(
      of({ items: [openNote], nextCursor: 'next', hasMore: true }),
      of({ items: [secondNote], nextCursor: null, hasMore: false }),
    );
    createComponent();

    frameCallback?.(0);

    expect(notas.list).toHaveBeenCalledWith('next');
    expect(component.notes()).toEqual([openNote, secondNote]);
  });

  it('funciona sem IntersectionObserver em navegadores legados', () => {
    Object.defineProperty(window, 'IntersectionObserver', { configurable: true, writable: true, value: undefined });
    notas.list.and.returnValue(of({ items: [], nextCursor: null, hasMore: false }));

    createComponent();

    expect(component.notes()).toEqual([]);
  });

  it('bloqueia impressão de nota fechada', () => {
    notas.list.and.returnValue(of({ items: [], nextCursor: null, hasMore: false }));
    createComponent();

    component.print({ ...openNote, status: 'FECHADA' });

    expect(notas.print).not.toHaveBeenCalled();
    expect(snackBar.open).toHaveBeenCalled();
  });

  it('gera chave idempotente, aceita 202 e atualiza a nota após concluir via RabbitMQ', () => {
    const unrelatedNote = { ...openNote, id: 'note-2', numero: 2 };
    notas.list.and.returnValue(of({ items: [openNote, unrelatedNote], nextCursor: null, hasMore: false }));
    notas.print.and.returnValue(of({
      notaId: openNote.id,
      operacaoId: openNote.id,
      numero: 1,
      status: 'PROCESSANDO',
      fechadaAt: null,
      correlationId: 'corr-1',
    }));
    notas.waitForPrintCompletion.and.returnValue(of({
      notaId: openNote.id,
      numero: 1,
      statusNota: 'FECHADA',
      statusImpressao: 'CONCLUIDA',
      fechadaAt: '2026-08-16T11:00:00Z',
      erroCodigo: null,
      erroMensagem: null,
    }));
    createComponent();

    component.print(openNote);

    expect(notas.print).toHaveBeenCalledWith(openNote.id, jasmine.stringMatching(/^[0-9a-f-]{36}$/i));
    expect(notas.waitForPrintCompletion).toHaveBeenCalledOnceWith(openNote.id);
    expect(component.notes()[0].status).toBe('FECHADA');
    expect(component.notes()[1]).toEqual(unrelatedNote);
    expect(component.printingId()).toBeNull();
  });

  it('conclui imediatamente em replay de nota já fechada e trata rejeição ou processamento pendente', () => {
    notas.list.and.returnValue(of({ items: [openNote], nextCursor: null, hasMore: false }));
    notas.print.and.returnValue(of({
      notaId: openNote.id,
      operacaoId: openNote.id,
      numero: 1,
      status: 'FECHADA',
      fechadaAt: '2026-08-16T11:00:00Z',
      correlationId: 'corr-replay',
    }));
    createComponent();

    component.print(openNote);
    expect(notas.waitForPrintCompletion).not.toHaveBeenCalled();
    expect(component.notes()[0].status).toBe('FECHADA');

    // Rejeição assíncrona reportada no status
    component.notes.set([openNote]);
    snackBar.open.calls.reset();
    notas.print.and.returnValue(of({
      notaId: openNote.id,
      operacaoId: openNote.id,
      numero: 1,
      status: 'PROCESSANDO',
      fechadaAt: null,
      correlationId: 'corr-fail',
    }));
    notas.waitForPrintCompletion.and.returnValue(of({
      notaId: openNote.id,
      numero: 1,
      statusNota: 'ABERTA',
      statusImpressao: 'FALHA',
      fechadaAt: null,
      erroCodigo: 'produto.insufficient_stock',
      erroMensagem: 'Saldo insuficiente.',
    }));

    component.print(openNote);
    expect(component.notes()[0].status).toBe('ABERTA');
    expect(snackBar.open).toHaveBeenCalledWith('Saldo insuficiente.', 'Fechar', { duration: 6000 });

    // Ainda em processamento após limite de polling
    snackBar.open.calls.reset();
    notas.waitForPrintCompletion.and.returnValue(of({
      notaId: openNote.id,
      numero: 1,
      statusNota: 'ABERTA',
      statusImpressao: 'PROCESSANDO',
      fechadaAt: null,
      erroCodigo: null,
      erroMensagem: null,
    }));

    component.print(openNote);
    expect(snackBar.open).toHaveBeenCalledWith(
      'Impressão da nota #1 em processamento assíncrono via RabbitMQ.',
      'Fechar',
      { duration: 5000 },
    );
  });

  it('deixa o feedback de 503 exclusivamente para o interceptor global', () => {
    notas.list.and.returnValue(of({ items: [], nextCursor: null, hasMore: false }));
    notas.print.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    createComponent();
    snackBar.open.calls.reset();

    component.print(openNote);

    expect(snackBar.open).not.toHaveBeenCalled();
    expect(component.printingId()).toBeNull();
  });

  it('mostra o detalhe de uma falha de impressão que não seja 503', () => {
    notas.list.and.returnValue(of({ items: [], nextCursor: null, hasMore: false }));
    notas.print.and.returnValue(throwError(() => new HttpErrorResponse({
      status: 409,
      error: { detail: 'A nota já foi fechada.' },
    })));
    createComponent();
    snackBar.open.calls.reset();

    component.print(openNote);

    expect(snackBar.open).toHaveBeenCalledWith('A nota já foi fechada.', 'Fechar', { duration: 6000 });
  });

  it('exibe erro de listagem comum e deixa 503 para o interceptor', () => {
    notas.list.and.returnValue(throwError(() => new HttpErrorResponse({
      status: 400,
      error: { detail: 'Cursor inválido.' },
    })));
    createComponent();
    expect(component.errorMessage()).toBe('Cursor inválido.');

    fixture.destroy();
    notas.list.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    createComponent();
    expect(component.errorMessage()).toBeNull();
  });

  it('expande e recolhe os detalhes dos itens da nota', () => {
    const noteWithItems: NotaFiscal = {
      ...openNote,
      itens: [{
        id: 'item-1',
        produtoId: 'product-1',
        produtoCodigo: 'SKU-01',
        produtoDescricao: 'Parafuso Inox',
        quantidade: 4,
      }],
    };
    notas.list.and.returnValue(of({ items: [noteWithItems], nextCursor: null, hasMore: false }));
    createComponent();

    component.toggleDetails(noteWithItems.id);
    fixture.detectChanges();
    expect(component.expandedNoteId()).toBe(noteWithItems.id);
    expect(fixture.nativeElement.textContent).toContain('SKU-01');
    expect(fixture.nativeElement.textContent).toContain('Parafuso Inox');

    component.toggleDetails(noteWithItems.id);
    expect(component.expandedNoteId()).toBeNull();
  });

  it('permite excluir nota aberta, bloqueia nota fechada e delega 503 ao interceptor', () => {
    notas.list.and.returnValue(of({ items: [openNote], nextCursor: null, hasMore: false }));
    notas.delete.and.returnValue(of(void 0));
    createComponent();

    component.confirmDelete({ ...openNote, status: 'FECHADA' });
    expect(notas.delete).not.toHaveBeenCalled();
    expect(snackBar.open).toHaveBeenCalled();

    snackBar.open.calls.reset();
    component.requestDelete(openNote.id);
    expect(component.confirmDeleteId()).toBe(openNote.id);
    component.cancelDelete();
    expect(component.confirmDeleteId()).toBeNull();

    component.toggleDetails(openNote.id);
    component.requestDelete(openNote.id);
    component.confirmDelete(openNote);

    expect(notas.delete).toHaveBeenCalledWith(openNote.id);
    expect(component.notes()).toEqual([]);
    expect(component.expandedNoteId()).toBeNull();

    snackBar.open.calls.reset();
    notas.delete.and.returnValue(throwError(() => new HttpErrorResponse({
      status: 409,
      error: { detail: 'Impressão em andamento.' },
    })));
    component.confirmDelete(openNote);
    expect(snackBar.open).toHaveBeenCalledWith('Impressão em andamento.', 'Fechar', { duration: 6000 });

    snackBar.open.calls.reset();
    notas.delete.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.confirmDelete(openNote);
    expect(snackBar.open).not.toHaveBeenCalled();
  });

  function createComponent(): void {
    fixture = TestBed.createComponent(NotaListComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  }
});
