import { HttpErrorResponse } from '@angular/common/http';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { MatSnackBar } from '@angular/material/snack-bar';
import { provideRouter, Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { Produto } from '../../produtos/models/produto';
import { ProdutosService } from '../../produtos/services/produtos.service';
import { NotaFiscal } from '../models/nota';
import { NotasService } from '../services/notas.service';
import { NotaFormComponent } from './nota-form.component';

const product: Produto = {
  id: 'product-1',
  codigo: 'ABC-1',
  descricao: 'Produto de teste',
  saldo: 10,
  version: 1,
  createdAt: '2026-08-16T10:00:00Z',
  updatedAt: '2026-08-16T10:00:00Z',
};

const createdNote: NotaFiscal = {
  id: 'note-1',
  numero: 10,
  status: 'ABERTA',
  itens: [],
  createdAt: '2026-08-16T10:00:00Z',
  updatedAt: '2026-08-16T10:00:00Z',
  fechadaAt: null,
};

describe('NotaFormComponent', () => {
  let fixture: ComponentFixture<NotaFormComponent>;
  let component: NotaFormComponent;
  let produtos: jasmine.SpyObj<ProdutosService>;
  let notas: jasmine.SpyObj<NotasService>;
  let snackBar: jasmine.SpyObj<MatSnackBar>;
  let router: Router;

  beforeEach(async () => {
    produtos = jasmine.createSpyObj<ProdutosService>('ProdutosService', ['list']);
    notas = jasmine.createSpyObj<NotasService>('NotasService', ['create']);
    snackBar = jasmine.createSpyObj<MatSnackBar>('MatSnackBar', ['open']);
    produtos.list.and.returnValue(of({ items: [product], nextCursor: null, hasMore: false }));

    await TestBed.configureTestingModule({
      imports: [NotaFormComponent],
      providers: [
        provideRouter([]),
        provideNoopAnimations(),
        { provide: ProdutosService, useValue: produtos },
        { provide: NotasService, useValue: notas },
        { provide: MatSnackBar, useValue: snackBar },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(NotaFormComponent);
    component = fixture.componentInstance;
    router = TestBed.inject(Router);
    fixture.detectChanges();
  });

  it('cria o primeiro item e percorre o catálogo no OnInit', () => {
    expect(component.items.length).toBe(1);
    expect(component.products()).toEqual([product]);
    expect(component.loadingProducts()).toBeFalse();
    expect(produtos.list).toHaveBeenCalledWith(null, 100);
  });

  it('percorre todas as páginas do catálogo por cursor', () => {
    const secondProduct = { ...product, id: 'product-2', codigo: 'ABC-2' };
    produtos.list.calls.reset();
    produtos.list.and.returnValues(
      of({ items: [product], nextCursor: 'catalog-2', hasMore: true }),
      of({ items: [secondProduct], nextCursor: null, hasMore: false }),
    );

    component.ngOnInit();

    expect(produtos.list).toHaveBeenCalledWith('catalog-2', 100);
    expect(component.products()).toEqual([product, secondProduct]);
  });

  it('adiciona e remove itens sem permitir formulário vazio', () => {
    component.addItem();
    expect(component.items.length).toBe(2);
    component.removeItem(1);
    component.removeItem(0);
    expect(component.items.length).toBe(1);
  });

  it('trata produto removido do catálogo como erro de domínio da tela, sem lançar exceção', () => {
    component.items.at(0).setValue({ produtoId: 'missing', quantidade: 1 });

    expect(() => component.submit()).not.toThrow();
    expect(notas.create).not.toHaveBeenCalled();
    expect(component.errorMessage()).toContain('não está mais disponível');
  });

  it('impede o mesmo produto em dois itens', () => {
    component.items.at(0).setValue({ produtoId: product.id, quantidade: 1 });
    component.addItem();
    component.items.at(1).setValue({ produtoId: product.id, quantidade: 2 });

    component.submit();

    expect(notas.create).not.toHaveBeenCalled();
    expect(component.errorMessage()).toContain('apenas uma vez');
  });

  it('não envia um formulário inválido ou durante outra emissão', () => {
    component.items.at(0).setValue({ produtoId: '', quantidade: 0 });
    component.submit();
    expect(notas.create).not.toHaveBeenCalled();

    component.items.at(0).setValue({ produtoId: product.id, quantidade: 1 });
    component.saving.set(true);
    component.submit();
    expect(notas.create).not.toHaveBeenCalled();
  });

  it('expõe falha funcional de emissão e delega 503 ao interceptor', () => {
    component.items.at(0).setValue({ produtoId: product.id, quantidade: 1 });
    notas.create.and.returnValue(throwError(() => new HttpErrorResponse({
      status: 422,
      error: { detail: 'Saldo insuficiente.' },
    })));

    component.submit();
    expect(component.errorMessage()).toBe('Saldo insuficiente.');

    notas.create.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.submit();
    expect(component.errorMessage()).toBeNull();
  });

  it('trata falha de catálogo sem manter o loading bloqueado', () => {
    produtos.list.and.returnValue(throwError(() => new HttpErrorResponse({ status: 400 })));
    component.ngOnInit();
    expect(component.errorMessage()).toBe('Não foi possível carregar o catálogo.');
    expect(component.loadingProducts()).toBeFalse();

    produtos.list.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.ngOnInit();
    expect(component.errorMessage()).toBeNull();
  });

  it('emite uma nota válida e retorna para a listagem', () => {
    const navigate = spyOn(router, 'navigate').and.resolveTo(true);
    notas.create.and.returnValue(of(createdNote));
    component.items.at(0).setValue({ produtoId: product.id, quantidade: 3 });

    component.submit();

    expect(notas.create).toHaveBeenCalledWith({
      itens: [{
        produtoId: product.id,
        quantidade: 3,
      }],
    });
    expect(snackBar.open).toHaveBeenCalled();
    expect(navigate).toHaveBeenCalledWith(['/notas']);
    expect(component.saving()).toBeFalse();
  });
});
