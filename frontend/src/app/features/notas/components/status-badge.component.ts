import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { MatChipsModule } from '@angular/material/chips';
import { StatusNF } from '../models/nota';

@Component({
    selector: 'app-status-badge',
    imports: [MatChipsModule],
    template: `
      <span class="status-badge" [class.open]="status() === 'ABERTA'" [class.closed]="status() === 'FECHADA'">
        {{ status() === 'ABERTA' ? 'Aberta' : 'Fechada' }}
      </span>
    `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class StatusBadgeComponent {
  readonly status = input.required<StatusNF>();
}
