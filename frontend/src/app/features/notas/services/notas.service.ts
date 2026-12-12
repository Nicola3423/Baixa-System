import { HttpClient, HttpHeaders, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, concatMap, last, retry, take, takeWhile, timer } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { exponentialRetryDelay } from '../../../core/services/retry';
import {
  CreateNotaRequest,
  ImprimirNotaResponse,
  NotaFiscal,
  NotaPage,
  StatusImpressaoNota,
  UpdateNotaRequest,
} from '../models/nota';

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

  getById(id: string): Observable<NotaFiscal> {
    return this.http.get<NotaFiscal>(`${this.url}/${id}`).pipe(
      retry({ count: 3, delay: exponentialRetryDelay }),
    );
  }

  create(request: CreateNotaRequest): Observable<NotaFiscal> {
    return this.http.post<NotaFiscal>(this.url, request);
  }

  update(id: string, request: UpdateNotaRequest): Observable<NotaFiscal> {
    return this.http.put<NotaFiscal>(`${this.url}/${id}`, request);
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.url}/${id}`);
  }

  print(id: string, idempotencyKey: string): Observable<ImprimirNotaResponse> {
    const headers = new HttpHeaders().set('Idempotency-Key', idempotencyKey);
    return this.http.post<ImprimirNotaResponse>(`${this.url}/${id}/imprimir`, null, { headers }).pipe(
      retry({ count: 3, delay: exponentialRetryDelay }),
    );
  }

  getPrintStatus(id: string): Observable<StatusImpressaoNota> {
    return this.http.get<StatusImpressaoNota>(`${this.url}/${id}/impressao`);
  }

  waitForPrintCompletion(
    id: string,
    pollIntervalMs = 400,
    maxAttempts = 20,
  ): Observable<StatusImpressaoNota> {
    return timer(0, pollIntervalMs).pipe(
      take(maxAttempts),
      concatMap(() => this.getPrintStatus(id)),
      takeWhile(
        (status) => status.statusImpressao === 'PROCESSANDO' || status.statusImpressao === 'PENDENTE',
        true,
      ),
      last(),
    );
  }
}
