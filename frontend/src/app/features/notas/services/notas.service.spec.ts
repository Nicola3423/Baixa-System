import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { environment } from '../../../../environments/environment';
import { NotaFiscal, NotaPage } from '../models/nota';
import { NotasService } from './notas.service';

const note: NotaFiscal = {
  id: 'note-1',
  numero: 42,
  status: 'ABERTA',
  itens: [],
  createdAt: '2026-08-16T10:00:00Z',
  updatedAt: '2026-08-16T10:00:00Z',
  fechadaAt: null,
};

describe('NotasService', () => {
  let service: NotasService;
  let http: HttpTestingController;
  const baseUrl = `${environment.apiGatewayUrl}/api/notas`;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), NotasService],
    });
    service = TestBed.inject(NotasService);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('lista notas com cursor e limite', () => {
    const page: NotaPage = { items: [note], nextCursor: null, hasMore: false };
    service.list('cursor-42', 10).subscribe((value) => expect(value).toEqual(page));

    const request = http.expectOne((candidate) => candidate.url === baseUrl);
    expect(request.request.method).toBe('GET');
    expect(request.request.params.get('cursor')).toBe('cursor-42');
    expect(request.request.params.get('limit')).toBe('10');
    request.flush(page);
  });

  it('omite o cursor quando a primeira página é solicitada', () => {
    service.list().subscribe();

    const request = http.expectOne((candidate) => candidate.url === baseUrl);
    expect(request.request.params.has('cursor')).toBeFalse();
    expect(request.request.params.get('limit')).toBe('50');
    request.flush({ items: [], nextCursor: null, hasMore: false } satisfies NotaPage);
  });

  it('busca, cria, atualiza e exclui notas nos contratos corretos', () => {
    service.getById(note.id).subscribe((value) => expect(value).toEqual(note));
    const get = http.expectOne(`${baseUrl}/${note.id}`);
    expect(get.request.method).toBe('GET');
    get.flush(note);

    const body = {
      itens: [{ produtoId: 'product-1', quantidade: 2 }],
    };
    service.create(body).subscribe((value) => expect(value).toEqual(note));
    const post = http.expectOne(baseUrl);
    expect(post.request.method).toBe('POST');
    expect(post.request.body).toEqual(body);
    post.flush(note);

    service.update(note.id, body).subscribe((value) => expect(value).toEqual(note));
    const put = http.expectOne(`${baseUrl}/${note.id}`);
    expect(put.request.method).toBe('PUT');
    expect(put.request.body).toEqual(body);
    put.flush(note);

    let deleted = false;
    service.delete(note.id).subscribe(() => deleted = true);
    const del = http.expectOne(`${baseUrl}/${note.id}`);
    expect(del.request.method).toBe('DELETE');
    del.flush(null);
    expect(deleted).toBeTrue();
  });

  it('reutiliza a chave de idempotência no contrato de impressão', () => {
    const response = { id: note.id, numero: note.numero, status: 'FECHADA' as const, fechadaAt: '2026-08-16T11:00:00Z' };
    service.print(note.id, 'idem-123').subscribe((value) => expect(value).toEqual(response));

    const request = http.expectOne(`${baseUrl}/${note.id}/imprimir`);
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe('idem-123');
    expect(request.request.body).toBeNull();
    request.flush(response);
  });
});
