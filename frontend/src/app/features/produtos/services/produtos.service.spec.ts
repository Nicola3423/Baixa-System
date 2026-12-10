import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../../environments/environment';
import { Produto, ProdutoPage } from '../models/produto';
import { ProdutosService } from './produtos.service';

const product: Produto = {
  id: 'product-1',
  codigo: 'ABC-1',
  descricao: 'Produto de teste',
  saldo: 10,
  version: 2,
  createdAt: '2026-08-16T10:00:00Z',
  updatedAt: '2026-08-16T10:00:00Z',
};

describe('ProdutosService', () => {
  let service: ProdutosService;
  let http: HttpTestingController;
  const baseUrl = `${environment.apiGatewayUrl}/api/produtos`;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), ProdutosService],
    });
    service = TestBed.inject(ProdutosService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('lista por cursor e limite usando paginação keyset', () => {
    const page: ProdutoPage = { items: [product], nextCursor: 'next-1', hasMore: true };
    let result: ProdutoPage | undefined;

    service.list('cursor-1', 25).subscribe((value) => result = value);

    const request = http.expectOne((candidate) => candidate.url === baseUrl);
    expect(request.request.params.get('cursor')).toBe('cursor-1');
    expect(request.request.params.get('limit')).toBe('25');
    request.flush(page);
    expect(result).toEqual(page);
  });

  it('busca, cria e atualiza produtos nos contratos corretos', () => {
    service.getById(product.id).subscribe((value) => expect(value).toEqual(product));
    http.expectOne(`${baseUrl}/${product.id}`).flush(product);

    const create = { codigo: 'ABC-1', descricao: 'Produto de teste', saldo: 10 };
    service.create(create).subscribe((value) => expect(value).toEqual(product));
    const post = http.expectOne(baseUrl);
    expect(post.request.method).toBe('POST');
    expect(post.request.body).toEqual(create);
    post.flush(product);

    const update = { codigo: 'ABC-1', descricao: 'Atualizado', expectedVersion: 2 };
    service.update(product.id, update).subscribe((value) => expect(value).toEqual(product));
    const put = http.expectOne(`${baseUrl}/${product.id}`);
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual(update);
    put.flush(product);

    let deleted = false;
    service.delete(product.id, 2).subscribe(() => deleted = true);
    const del = http.expectOne((request) => request.url === `${baseUrl}/${product.id}`);
    expect(del.request.method).toBe('DELETE');
    expect(del.request.params.get('expectedVersion')).toBe('2');
    del.flush(null);
    expect(deleted).toBeTrue();
  });

  it('procura código em todas as páginas e respeita o id ignorado', () => {
    let exists: boolean | undefined;
    service.codeExists(' abc-1 ', 'another-id').subscribe((value) => exists = value);

    const first = http.expectOne((request) => request.url === baseUrl && request.params.get('limit') === '100');
    first.flush({ items: [], nextCursor: 'page-2', hasMore: true } satisfies ProdutoPage);
    const second = http.expectOne((request) => request.url === baseUrl && request.params.get('cursor') === 'page-2');
    second.flush({ items: [product], nextCursor: null, hasMore: false } satisfies ProdutoPage);
    expect(exists).toBeTrue();

    service.codeExists('ABC-1', product.id).subscribe((value) => exists = value);
    http.expectOne((request) => request.url === baseUrl && !request.params.has('cursor'))
      .flush({ items: [product], nextCursor: null, hasMore: false } satisfies ProdutoPage);
    expect(exists).toBeFalse();
  });
});
