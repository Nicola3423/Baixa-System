import { inject, Injectable } from '@angular/core';
import { AbstractControl, AsyncValidator, ValidationErrors } from '@angular/forms';
import { Observable, catchError, map, of, switchMap, timer } from 'rxjs';
import { ProdutosService } from './produtos.service';

@Injectable({ providedIn: 'root' })
export class ProdutoCodeValidator implements AsyncValidator {
  private readonly produtos = inject(ProdutosService);

  validate(control: AbstractControl, ignoredId?: string): Observable<ValidationErrors | null> {
    const code = String(control.value ?? '').trim();
    if (!code || control.hasError('required') || control.hasError('maxlength')) {
      return of(null);
    }

    return timer(350).pipe(
      switchMap(() => this.produtos.codeExists(code, ignoredId)),
      map((exists) => exists ? { codigoDuplicado: true } : null),
      catchError(() => of({ validacaoIndisponivel: true })),
    );
  }
}
