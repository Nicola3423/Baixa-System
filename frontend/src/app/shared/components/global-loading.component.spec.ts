import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideNoopAnimations } from '@angular/platform-browser/animations';
import { LoadingService } from '../../core/services/loading.service';
import { GlobalLoadingComponent } from './global-loading.component';

describe('GlobalLoadingComponent', () => {
  let fixture: ComponentFixture<GlobalLoadingComponent>;
  let loading: LoadingService;

  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [GlobalLoadingComponent],
      providers: [provideNoopAnimations(), LoadingService],
    }).compileComponents();
    fixture = TestBed.createComponent(GlobalLoadingComponent);
    loading = TestBed.inject(LoadingService);
  });

  it('mostra a barra apenas enquanto existem requisições pendentes', () => {
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('mat-progress-bar')).toBeNull();

    loading.begin();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('mat-progress-bar')).not.toBeNull();

    loading.end();
    fixture.detectChanges();
    expect(fixture.nativeElement.querySelector('mat-progress-bar')).toBeNull();
  });
});
