import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { GlobalLoadingComponent } from './shared/components/global-loading.component';

@Component({
    selector: 'app-root',
    imports: [RouterOutlet, GlobalLoadingComponent],
    template: `
    <app-global-loading />
    <router-outlet />
  `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class AppComponent {}
