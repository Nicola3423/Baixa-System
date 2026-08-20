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
    <header class="page-header"><div><p class="eyebrow">Faturamento</p><h1>Emitir nota fiscal</h1></div></header>
    <mat-card class="form-card wide">
      <form [formGroup]="form" (ngSubmit)="submit()">
        <div formArrayName="itens" class="invoice-items">
          @for (item of items.controls; track item; let index = $index) {
            <div class="invoice-item" [formGroupName]="index">
              <mat-form-field appearance="outline">
                <mat-label>Produto</mat-label>
                <mat-select formControlName="produtoId">
                  @for (produto of products(); track produto.id) {
                    <mat-option [value]="produto.id">{{ produto.codigo }} — {{ produto.descricao }} ({{ produto.saldo }})</mat-option>
                  }
                </mat-select>
                @if (item.controls.produtoId.hasError('required')) { <mat-error>Selecione um produto.</mat-error> }
              </mat-form-field>
              <mat-form-field appearance="outline">
                <mat-label>Quantidade</mat-label>
                <input matInput type="number" min="1" step="1" formControlName="quantidade" />
                @if (item.controls.quantidade.hasError('min')) { <mat-error>A quantidade mínima é 1.</mat-error> }
              </mat-form-field>
              <button mat-button color="warn" type="button" [disabled]="items.length === 1" (click)="removeItem(index)">Remover</button>
            </div>
          }
        </div>
        <button mat-stroked-button type="button" (click)="addItem()" [disabled]="loadingProducts()">Adicionar item</button>
        @if (loadingProducts()) { <div class="inline-loading"><mat-spinner diameter="24" /><span>Carregando catálogo…</span></div> }
        @if (errorMessage()) { <div class="error-panel" role="alert">{{ errorMessage() }}</div> }
        <div class="form-actions">
          <a mat-button routerLink="/notas">Cancelar</a>
          <button mat-flat-button color="primary" type="submit" [disabled]="saving() || loadingProducts()">
            @if (saving()) { <mat-spinner diameter="20" /> } @else { Emitir nota }
          </button>
        </div>
      </form>
    </mat-card>
  `,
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

  // OnInit cria o primeiro item e carrega o catálogo completo percorrendo os cursores da API.
  ngOnInit(): void {
    this.addItem();
    this.loadingProducts.set(true);
    this.produtosService.list(null, 100).pipe(
      expand((page) => page.hasMore && page.nextCursor ? this.produtosService.list(page.nextCursor, 100) : EMPTY),
      map((page) => page.items),
      reduce((all, pageItems) => [...all, ...pageItems], [] as Produto[]),
      catchError((error: unknown) => {
        this.errorMessage.set(this.isServiceUnavailable(error)
          ? null
          : this.describeError(error, 'Não foi possível carregar o catálogo.'));
        return EMPTY;
      }),
      finalize(() => this.loadingProducts.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((products) => this.products.set(products));
  }

  // OnDestroy cancela carregamento e emissão pendentes via takeUntilDestroyed.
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
    if (this.form.invalid || this.saving()) {
      return;
    }
    const rawItems = this.items.getRawValue();
    if (new Set(rawItems.map((item) => item.produtoId)).size !== rawItems.length) {
      this.errorMessage.set('Cada produto deve aparecer apenas uma vez na nota.');
      return;
    }
    const requestItems = [];
    for (const item of rawItems) {
      const product = this.products().find((candidate) => candidate.id === item.produtoId);
      if (!product) {
        this.errorMessage.set('Produto selecionado não está mais disponível. Atualize o catálogo e tente novamente.');
        return;
      }
      requestItems.push({
        produtoId: product.id,
        quantidade: item.quantidade,
      });
    }

    this.saving.set(true);
    this.errorMessage.set(null);
    this.notasService.create({ itens: requestItems }).pipe(
      catchError((error: unknown) => {
        this.errorMessage.set(this.isServiceUnavailable(error)
          ? null
          : this.describeError(error, 'Não foi possível emitir a nota.'));
        return EMPTY;
      }),
      finalize(() => this.saving.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((nota) => {
      this.snackBar.open(`Nota #${nota.numero} emitida com sucesso.`, 'Fechar', { duration: 4500 });
      void this.router.navigate(['/notas']);
    });
  }

  private describeError(error: unknown, fallback: string): string {
    return error instanceof HttpErrorResponse && error.error?.detail ? String(error.error.detail) : fallback;
  }

  private isServiceUnavailable(error: unknown): boolean {
    return error instanceof HttpErrorResponse && error.status === 503;
  }
}
