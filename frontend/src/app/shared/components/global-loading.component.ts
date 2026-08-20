import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { MatProgressBarModule } from '@angular/material/progress-bar';
import { LoadingService } from '../../core/services/loading.service';

@Component({
    selector: 'app-global-loading',
    imports: [MatProgressBarModule],
    template: `
    @if (loading.isLoading()) {
      <mat-progress-bar class="global-loading" mode="indeterminate" aria-label="Carregando" />
    }
  `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class GlobalLoadingComponent {
  readonly loading = inject(LoadingService);
}
