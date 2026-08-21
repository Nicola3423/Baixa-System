import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormArray, FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSelectModule } from '@angular/material/select';
import { MatSnackBar } from '@angular/material/snack-bar';
import { Router, RouterLink } from '@angular/router';
import { EMPTY, catchError, expand, finalize, map, reduce } from 'rxjs';
import { Produto } from '../../produtos/models/produto';
import { ProdutosService } from '../../produtos/services/produtos.service';
import { NotasService } from '../services/notas.service';

type ItemForm = FormGroup<{
  produtoId: FormControl<string>;
  quantidade: FormControl<number>;
}>;

@Component({
    imports: [ReactiveFormsModule, RouterLink, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatProgressSpinnerModule, MatSelectModule],
    template: `
    <header class="page-header">
      <div class="header-title-group">
        <p class="eyebrow">Faturamento / Emissão</p>
        <h1>Emitir Nova Nota Fiscal</h1>
      </div>
      <div class="header-actions">
        <a mat-button routerLink="/notas">← Voltar para Lista</a>
      </div>
    </header>

    <mat-card class="form-card wide">
      <form [formGroup]="form" (ngSubmit)="submit()">
        <div class="items-header">
          <h3>Itens da Nota Fiscal</h3>
          <p class="items-subtitle">Selecione os produtos e as quantidades que constarão na nota.</p>
        </div>

        <div formArrayName="itens" class="invoice-items-container">
          @for (item of items.controls; track item; let index = $index) {
            <div class="invoice-item-card" [formGroupName]="index">
              <mat-form-field appearance="outline">
                <mat-label>Produto do Catálogo</mat-label>
                <mat-select formControlName="produtoId">
                  @for (produto of products(); track produto.id) {
                    <mat-option [value]="produto.id">
                      <strong>{{ produto.codigo }}</strong> — {{ produto.descricao }} (Saldo: {{ produto.saldo }})
                    </mat-option>
                  }
                </mat-select>
                @if (item.controls.produtoId.hasError('required')) {
                  <mat-error>Selecione um produto da lista.</mat-error>
                }
              </mat-form-field>

              <mat-form-field appearance="outline">
                <mat-label>Qtd</mat-label>
                <input matInput type="number" min="1" step="1" formControlName="quantidade" />
                @if (item.controls.quantidade.hasError('min')) {
                  <mat-error>Mínimo 1 un.</mat-error>
                }
              </mat-form-field>

              <button mat-icon-button color="warn" type="button"
                style="height: 48px; width: 48px; border-radius: 8px;"
                [disabled]="items.length === 1"
                (click)="removeItem(index)"
                aria-label="Remover item">
                🗑️
              </button>
            </div>
          }
        </div>

        <div class="items-action-row">
          <button mat-stroked-button color="primary" type="button" (click)="addItem()" [disabled]="loadingProducts()">
            <span>+ Adicionar Outro Produto</span>
          </button>

          <div class="invoice-summary-bar">
            <span>Total de Itens: <strong>{{ items.length }}</strong></span>
            <span>Total de Unidades: <strong>{{ totalQuantity() }}</strong></span>
          </div>
        </div>

        @if (loadingProducts()) {
          <div class="inline-loading">
            <mat-spinner diameter="24" />
            <span>Carregando catálogo de produtos…</span>
          </div>
        }

        @if (errorMessage()) {
          <div class="error-panel" role="alert">
            <span>⚠️ {{ errorMessage() }}</span>
          </div>
        }

        <div class="form-actions">
          <a mat-button routerLink="/notas">Cancelar</a>
          <button mat-flat-button class="btn-primary" type="submit" [disabled]="saving() || loadingProducts()">
            @if (saving()) { <mat-spinner diameter="20" /> } @else { Emitir Nota Fiscal }
          </button>
        </div>
      </form>
    </mat-card>
  `,
    styles: [`
      .items-header {
        margin-bottom: 16px;
      }
      .items-header h3 {
        margin: 0;
        font-size: 1.15rem;
        font-weight: 750;
        color: var(--slate-800);
      }
      .items-subtitle {
        margin: 4px 0 0;
        font-size: 0.85rem;
        color: var(--slate-500);
      }
      .items-action-row {
        display: flex;
        align-items: center;
        justify-content: space-between;
        gap: 16px;
        margin-top: 8px;
        flex-wrap: wrap;
      }
    `],
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class NotaFormComponent implements OnInit, OnDestroy {
  readonly products = signal<Produto[]>([]);
  readonly loadingProducts = signal(false);
  readonly saving = signal(false);
  readonly errorMessage = signal<string | null>(null);
  readonly form = new FormGroup({ itens: new FormArray<ItemForm>([]) });
  private readonly produtosService = inject(ProdutosService);
  private readonly notasService = inject(NotasService);
  private readonly router = inject(Router);
  private readonly snackBar = inject(MatSnackBar);
  private readonly destroyRef = inject(DestroyRef);

  get items(): FormArray<ItemForm> {
    return this.form.controls.itens;
  }

  totalQuantity(): number {
    return this.items.controls.reduce((sum, item) => sum + (Number(item.controls.quantidade.value) || 0), 0);
  }

  ngOnInit(): void {
    this.addItem();
    this.loadAllProducts();
  }

  ngOnDestroy(): void {
    this.form.disable({ emitEvent: false });
  }

  addItem(): void {
    this.items.push(new FormGroup({
      produtoId: new FormControl('', { nonNullable: true, validators: [Validators.required] }),
      quantidade: new FormControl(1, { nonNullable: true, validators: [Validators.required, Validators.min(1)] }),
    }));
  }

  removeItem(index: number): void {
    if (this.items.length > 1) {
      this.items.removeAt(index);
    }
  }

  submit(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.saving() || this.loadingProducts()) {
      return;
    }
    const rawItems = this.form.getRawValue().itens;
    const duplicatedProduct = rawItems.some(
      (item, index) => rawItems.findIndex((other) => other.produtoId === item.produtoId) !== index
    );
    if (duplicatedProduct) {
      this.errorMessage.set('Um mesmo produto não pode ser adicionado duas vezes na mesma nota. Ajuste as quantidades.');
      return;
    }

    this.saving.set(true);
    this.errorMessage.set(null);
    this.notasService.create({ itens: rawItems }).pipe(
      catchError((error: unknown) => {
        this.errorMessage.set(this.describeError(error));
        return EMPTY;
      }),
      finalize(() => this.saving.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((nota) => {
      this.snackBar.open(`Nota #${nota.numero} emitida com sucesso!`, 'Fechar', { duration: 4000 });
      void this.router.navigate(['/notas']);
    });
  }

  private loadAllProducts(): void {
    this.loadingProducts.set(true);
    this.produtosService.list(null).pipe(
      expand((page) => page.hasMore && page.nextCursor ? this.produtosService.list(page.nextCursor) : EMPTY),
      map((page) => page.items),
      reduce((accumulated: Produto[], current: Produto[]) => [...accumulated, ...current], []),
      catchError((error: unknown) => {
        this.errorMessage.set(this.describeError(error));
        return EMPTY;
      }),
      finalize(() => this.loadingProducts.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((all) => this.products.set(all));
  }

  private describeError(error: unknown): string {
    return error instanceof HttpErrorResponse && error.error?.detail
      ? String(error.error.detail)
      : 'Não foi possível salvar a nota fiscal.';
  }
}
