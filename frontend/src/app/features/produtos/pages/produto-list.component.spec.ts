import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { provideRouter } from '@angular/router';
import { of, throwError } from 'rxjs';
import { Produto } from '../models/produto';
import { ProdutosService } from '../services/produtos.service';
import { ProdutoListComponent } from './produto-list.component';

const product: Produto = {
  id: 'product-1',
  codigo: 'ABC-1',
  descricao: 'Produto de teste',
  saldo: 10,
  version: 1,
  createdAt: '2026-08-16T10:00:00Z',
  updatedAt: '2026-08-16T10:00:00Z',
};

describe('ProdutoListComponent', () => {
  let fixture: ComponentFixture<ProdutoListComponent>;
  let component: ProdutoListComponent;
  let service: jasmine.SpyObj<ProdutosService>;

  beforeEach(async () => {
    service = jasmine.createSpyObj<ProdutosService>('ProdutosService', ['list']);
    await TestBed.configureTestingModule({
      imports: [ProdutoListComponent],
      providers: [
        provideRouter([]),
        provideNoopAnimations(),
        { provide: ProdutosService, useValue: service },
      ],
    }).compileComponents();
  });

  it('carrega a primeira página e busca a próxima somente perto do fim', () => {
    const second = { ...product, id: 'product-2', codigo: 'ABC-2' };
    service.list.and.returnValues(
      of({ items: [product], nextCursor: 'cursor-2', hasMore: true }),
      of({ items: [second], nextCursor: null, hasMore: false }),
    );
    createComponent();

    component.onScroll(scrollEvent(1000, 100, 100));
    expect(service.list).toHaveBeenCalledTimes(1);

    component.onScroll(scrollEvent(1000, 850, 100));
    expect(service.list).toHaveBeenCalledWith('cursor-2');
    expect(component.products()).toEqual([product, second]);
    expect(component.hasMore()).toBeFalse();
    expect(component.loading()).toBeFalse();
  });

  it('não dispara nova página durante carregamento ou depois do fim', () => {
    service.list.and.returnValue(of({ items: [product], nextCursor: null, hasMore: false }));
    createComponent();

    component.onScroll(scrollEvent(1000, 900, 100));
    component.loading.set(true);
    component.hasMore.set(true);
    component.onScroll(scrollEvent(1000, 900, 100));

    expect(service.list).toHaveBeenCalledTimes(1);
  });

  it('exibe detalhe de erro funcional e encerra o loading', () => {
    service.list.and.returnValue(throwError(() => new HttpErrorResponse({
      status: 400,
      error: { detail: 'Cursor inválido.' },
    })));
    createComponent();

    expect(component.errorMessage()).toBe('Cursor inválido.');
    expect(component.loading()).toBeFalse();
  });

  it('usa mensagem padrão e deixa 503 para o interceptor global', () => {
    service.list.and.returnValue(throwError(() => new Error('unexpected')));
    createComponent();
    expect(component.errorMessage()).toBe('Não foi possível carregar os produtos.');

    fixture.destroy();
    service.list.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    createComponent();
    expect(component.errorMessage()).toBeNull();
  });

  it('completa o fluxo de paginação no OnDestroy', () => {
    service.list.and.returnValue(of({ items: [], nextCursor: null, hasMore: false }));
    createComponent();

    expect(() => fixture.destroy()).not.toThrow();
  });

  function createComponent(): void {
    fixture = TestBed.createComponent(ProdutoListComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
  }

  function scrollEvent(scrollHeight: number, scrollTop: number, clientHeight: number): Event {
    return { currentTarget: { scrollHeight, scrollTop, clientHeight } } as unknown as Event;
  }
});
