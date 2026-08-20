import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, convertToParamMap, provideRouter, Router } from '@angular/router';
import { of, throwError } from 'rxjs';
import { Produto } from '../models/produto';
import { ProdutoCodeValidator } from '../services/produto-code.validator';
import { ProdutosService } from '../services/produtos.service';
import { ProdutoFormComponent } from './produto-form.component';

const product: Produto = {
  id: 'product-1',
  codigo: 'ABC-1',
  descricao: 'Produto de teste',
  saldo: 10,
  version: 4,
  createdAt: '2026-08-16T10:00:00Z',
  updatedAt: '2026-08-16T10:00:00Z',
};

describe('ProdutoFormComponent', () => {
  let fixture: ComponentFixture<ProdutoFormComponent>;
  let component: ProdutoFormComponent;
  let service: jasmine.SpyObj<ProdutosService>;
  let validator: jasmine.SpyObj<ProdutoCodeValidator>;
  let snackBar: jasmine.SpyObj<MatSnackBar>;
  let navigate: jasmine.Spy;

  it('inicializa a criação sem buscar produto e mantém saldo editável', async () => {
    await setup();

    expect(component.productId()).toBeNull();
    expect(component.form.controls.saldo.enabled).toBeTrue();
    expect(service.getById).not.toHaveBeenCalled();
  });

  it('carrega a edição, preserva version e bloqueia alteração direta de saldo', async () => {
    await setup(product.id);

    expect(service.getById).toHaveBeenCalledOnceWith(product.id);
    expect(component.form.getRawValue()).toEqual({
      codigo: product.codigo,
      descricao: product.descricao,
      saldo: product.saldo,
    });
    expect(component.form.controls.saldo.disabled).toBeTrue();

    service.update.and.returnValue(of({ ...product, descricao: 'Atualizado', version: 5 }));
    component.form.controls.descricao.setValue('Atualizado');
    component.submit();

    expect(service.update).toHaveBeenCalledWith(product.id, {
      codigo: product.codigo,
      descricao: 'Atualizado',
      expectedVersion: 4,
    });
    expect(snackBar.open).toHaveBeenCalled();
    expect(navigate).toHaveBeenCalledWith(['/produtos']);
    expect(component.saving()).toBeFalse();
  });

  it('cria um produto válido e inclui o saldo inicial', async () => {
    await setup();
    service.create.and.returnValue(of(product));
    setValidForm();

    component.submit();

    expect(service.create).toHaveBeenCalledWith({
      codigo: product.codigo,
      descricao: product.descricao,
      saldo: product.saldo,
    });
    expect(navigate).toHaveBeenCalledWith(['/produtos']);
  });

  it('não envia formulário inválido, pendente ou já em salvamento', async () => {
    await setup();

    component.submit();
    expect(service.create).not.toHaveBeenCalled();

    setValidForm();
    component.saving.set(true);
    component.submit();
    expect(service.create).not.toHaveBeenCalled();
  });

  it('mostra detalhe funcional e sempre encerra o estado de salvamento', async () => {
    await setup();
    setValidForm();
    service.create.and.returnValue(throwError(() => new HttpErrorResponse({
      status: 409,
      error: { detail: 'Código já cadastrado.' },
    })));

    component.submit();

    expect(component.errorMessage()).toBe('Código já cadastrado.');
    expect(component.saving()).toBeFalse();
  });

  it('usa mensagem padrão para erro inesperado e delega 503 ao interceptor', async () => {
    await setup();
    setValidForm();
    service.create.and.returnValue(throwError(() => new Error('network')));
    component.submit();
    expect(component.errorMessage()).toBe('Não foi possível salvar o produto.');

    service.create.and.returnValue(throwError(() => new HttpErrorResponse({ status: 503 })));
    component.submit();
    expect(component.errorMessage()).toBeNull();
  });

  it('trata falha no fetch de edição e desabilita o formulário ao destruir', async () => {
    await setup(product.id, throwError(() => new HttpErrorResponse({
      status: 404,
      error: { detail: 'Produto não encontrado.' },
    })));

    expect(component.errorMessage()).toBe('Produto não encontrado.');
    fixture.destroy();
    expect(component.form.disabled).toBeTrue();
  });

  async function setup(id?: string, fetchResult = of(product)): Promise<void> {
    service = jasmine.createSpyObj<ProdutosService>('ProdutosService', ['getById', 'create', 'update']);
    validator = jasmine.createSpyObj<ProdutoCodeValidator>('ProdutoCodeValidator', ['validate']);
    snackBar = jasmine.createSpyObj<MatSnackBar>('MatSnackBar', ['open']);
    service.getById.and.returnValue(fetchResult);
    validator.validate.and.returnValue(of(null));

    await TestBed.configureTestingModule({
      imports: [ProdutoFormComponent],
      providers: [
        provideRouter([]),
        provideNoopAnimations(),
        { provide: ProdutosService, useValue: service },
        { provide: ProdutoCodeValidator, useValue: validator },
        { provide: MatSnackBar, useValue: snackBar },
        { provide: ActivatedRoute, useValue: { paramMap: of(convertToParamMap(id ? { id } : {})) } },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(ProdutoFormComponent);
    component = fixture.componentInstance;
    navigate = spyOn(TestBed.inject(Router), 'navigate').and.resolveTo(true);
    fixture.detectChanges();
  }

  function setValidForm(): void {
    component.form.setValue({
      codigo: product.codigo,
      descricao: product.descricao,
      saldo: product.saldo,
    });
    component.form.controls.codigo.updateValueAndValidity();
  }
});
