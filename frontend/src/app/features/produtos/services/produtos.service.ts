import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { EMPTY, Observable, expand, map, reduce, retry } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { exponentialRetryDelay } from '../../../core/services/retry';
import { CreateProdutoRequest, Produto, ProdutoPage, UpdateProdutoRequest } from '../models/produto';

@Injectable({ providedIn: 'root' })
export class ProdutosService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiGatewayUrl}/api/produtos`;

  list(cursor: string | null = null, limit = 20): Observable<ProdutoPage> {
    let params = new HttpParams().set('limit', limit);
    if (cursor) {
      params = params.set('cursor', cursor);
    }
    return this.http.get<ProdutoPage>(this.url, { params }).pipe(
      retry({ count: 3, delay: exponentialRetryDelay }),
    );
  }

  getById(id: string): Observable<Produto> {
    return this.http.get<Produto>(`${this.url}/${id}`).pipe(
      retry({ count: 3, delay: exponentialRetryDelay }),
    );
  }

  create(request: CreateProdutoRequest): Observable<Produto> {
    return this.http.post<Produto>(this.url, request);
  }

  update(id: string, request: UpdateProdutoRequest): Observable<Produto> {
    return this.http.put<Produto>(`${this.url}/${id}`, request);
  }

  delete(id: string, expectedVersion: number): Observable<void> {
    const params = new HttpParams().set('expectedVersion', expectedVersion);
    return this.http.delete<void>(`${this.url}/${id}`, { params });
  }

  codeExists(code: string, ignoredId?: string): Observable<boolean> {
    const expected = code.trim().toLocaleUpperCase('pt-BR');
    return this.list(null, 100).pipe(
      expand((page) => page.hasMore && page.nextCursor ? this.list(page.nextCursor, 100) : EMPTY),
      map((page) => page.items.some((item) =>
        item.codigo.toLocaleUpperCase('pt-BR') === expected && item.id !== ignoredId,
      )),
      reduce((found, pageContainsCode) => found || pageContainsCode, false),
    );
  }
}
