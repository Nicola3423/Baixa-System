import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthService } from '../auth/auth.service';

let lastUnavailableFeedbackAt = 0;

export const errorInterceptor: HttpInterceptorFn = (request, next) => {
  const snackBar = inject(MatSnackBar);
  const auth = inject(AuthService);
  const router = inject(Router);

  return next(request).pipe(
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse && error.status === 503) {
        const now = Date.now();
        if (now - lastUnavailableFeedbackAt > 2000) {
          lastUnavailableFeedbackAt = now;
          snackBar.open(
            'Serviço temporariamente indisponível. Aguarde alguns instantes e tente novamente.',
            'Fechar',
            { duration: 6000 },
          );
        }
      }

      if (error instanceof HttpErrorResponse && error.status === 401 && auth.isAuthenticated()) {
        auth.logout();
        void router.navigate(['/login']);
      }

      return throwError(() => error);
    }),
  );
};
