import { HttpClient, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, retry } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { exponentialRetryDelay } from '../../../core/services/retry';
import { CreateNotaRequest, ImprimirNotaResponse, NotaFiscal, NotaPage } from '../models/nota';

@Injectable({ providedIn: 'root' })
export class NotasService {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiGatewayUrl}/api/notas`;

  list(cursor: string | null = null, limit = 50): Observable<NotaPage> {
    let params = new HttpParams().set('limit', limit);
    if (cursor) {
      params = params.set('cursor', cursor);
    }
    return this.http.get<NotaPage>(this.url, { params }).pipe(
      retry({ count: 3, delay: exponentialRetryDelay }),
    );
  }

  create(request: CreateNotaRequest): Observable<NotaFiscal> {
    return this.http.post<NotaFiscal>(this.url, request);
  }

  print(id: string, idempotencyKey: string): Observable<ImprimirNotaResponse> {
    const headers = new HttpHeaders().set('Idempotency-Key', idempotencyKey);
    return this.http.post<ImprimirNotaResponse>(`${this.url}/${id}/imprimir`, null, { headers }).pipe(
      retry({ count: 3, delay: exponentialRetryDelay }),
    );
  }
}
