import { HttpErrorResponse } from '@angular/common/http';
import { ObservableInput, throwError, timer } from 'rxjs';

export function exponentialRetryDelay(error: unknown, retryCount: number): ObservableInput<number> {
  const isTransient = error instanceof HttpErrorResponse &&
    (error.status === 0 || error.status === 408 || error.status === 429 || error.status >= 500);
  return isTransient
    ? timer(200 * 2 ** (retryCount - 1))
    : throwError(() => error);
}
