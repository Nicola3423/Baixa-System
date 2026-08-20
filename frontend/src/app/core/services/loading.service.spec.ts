import { TestBed } from '@angular/core/testing';
import { LoadingService } from './loading.service';

describe('LoadingService', () => {
  it('mantém o loading ativo até a última requisição concorrente terminar', () => {
    const service = TestBed.inject(LoadingService);

    service.begin();
    service.begin();
    expect(service.isLoading()).toBeTrue();

    service.end();
    expect(service.isLoading()).toBeTrue();

    service.end();
    service.end();
    expect(service.isLoading()).toBeFalse();
  });
});
