import { fakeAsync, TestBed, tick } from '@angular/core/testing';
import { FormControl, Validators } from '@angular/forms';
import { of, throwError } from 'rxjs';
import { ProdutoCodeValidator } from './produto-code.validator';
import { ProdutosService } from './produtos.service';

describe('ProdutoCodeValidator', () => {
  let validator: ProdutoCodeValidator;
  let produtos: jasmine.SpyObj<ProdutosService>;

  beforeEach(() => {
    produtos = jasmine.createSpyObj<ProdutosService>('ProdutosService', ['codeExists']);
    TestBed.configureTestingModule({
      providers: [ProdutoCodeValidator, { provide: ProdutosService, useValue: produtos }],
    });
    validator = TestBed.inject(ProdutoCodeValidator);
  });

  it('não consulta o servidor quando a validação síncrona já falhou', () => {
    const control = new FormControl('', { validators: [Validators.required] });
    let result: unknown;

    validator.validate(control).subscribe((value) => result = value);

    expect(result).toBeNull();
    expect(produtos.codeExists).not.toHaveBeenCalled();
  });

  it('marca código duplicado após o debounce', fakeAsync(() => {
    produtos.codeExists.and.returnValue(of(true));
    const control = new FormControl('ABC-1');
    let result: unknown;

    validator.validate(control, 'ignored-id').subscribe((value) => result = value);
    tick(349);
    expect(produtos.codeExists).not.toHaveBeenCalled();
    tick(1);

    expect(produtos.codeExists).toHaveBeenCalledWith('ABC-1', 'ignored-id');
    expect(result).toEqual({ codigoDuplicado: true });
  }));

  it('aceita código livre e transforma falha remota em erro de validação', fakeAsync(() => {
    const control = new FormControl('LIVRE');
    produtos.codeExists.and.returnValue(of(false));
    let result: unknown;
    validator.validate(control).subscribe((value) => result = value);
    tick(350);
    expect(result).toBeNull();

    produtos.codeExists.and.returnValue(throwError(() => new Error('offline')));
    validator.validate(control).subscribe((value) => result = value);
    tick(350);
    expect(result).toEqual({ validacaoIndisponivel: true });
  }));
});
