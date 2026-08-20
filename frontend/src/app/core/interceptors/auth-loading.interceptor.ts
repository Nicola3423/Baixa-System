import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { defer, finalize } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { LoadingService } from '../services/loading.service';

export const authLoadingInterceptor: HttpInterceptorFn = (request, next) => {
  const auth = inject(AuthService);
  const loading = inject(LoadingService);
  const token = auth.token();
  const correlationId = crypto.randomUUID();

  const authenticatedRequest = request.clone({
    setHeaders: {
      'X-Correlation-ID': correlationId,
      ...(token ? { Authorization: `Bearer ${token}` } : {}),
    },
  });

  // defer equilibra o contador também quando retry faz uma nova subscription HTTP.
  return defer(() => {
    loading.begin();
    return next(authenticatedRequest).pipe(finalize(() => loading.end()));
  });
};
