import { HttpErrorResponse } from '@angular/common/http';
import { fakeAsync, tick } from '@angular/core/testing';
import { firstValueFrom, from } from 'rxjs';
import { exponentialRetryDelay } from './retry';

describe('exponentialRetryDelay', () => {
  it('aguarda 200, 400 e 800 ms nas tentativas transitórias', fakeAsync(() => {
    const error = new HttpErrorResponse({ status: 503 });
    const emissions: number[] = [];

    from(exponentialRetryDelay(error, 1)).subscribe(() => emissions.push(1));
    tick(199);
    expect(emissions).toEqual([]);
    tick(1);
    expect(emissions).toEqual([1]);

    from(exponentialRetryDelay(error, 2)).subscribe(() => emissions.push(2));
    tick(400);
    from(exponentialRetryDelay(error, 3)).subscribe(() => emissions.push(3));
    tick(800);
    expect(emissions).toEqual([1, 2, 3]);
  }));

  it('não repete erros HTTP não transitórios', async () => {
    const error = new HttpErrorResponse({ status: 400 });

    await expectAsync(firstValueFrom(from(exponentialRetryDelay(error, 1)))).toBeRejectedWith(error);
  });
});
