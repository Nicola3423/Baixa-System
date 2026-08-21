import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { MatFormFieldModule } from '@angular/material/form-field';
import { MatInputModule } from '@angular/material/input';
import { MatProgressSpinnerModule } from '@angular/material/progress-spinner';
import { MatSnackBar } from '@angular/material/snack-bar';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { EMPTY, catchError, finalize, map, of, switchMap } from 'rxjs';
import { Produto } from '../models/produto';
import { ProdutoCodeValidator } from '../services/produto-code.validator';
import { ProdutosService } from '../services/produtos.service';

@Component({
    imports: [ReactiveFormsModule, RouterLink, MatButtonModule, MatCardModule, MatFormFieldModule, MatInputModule, MatProgressSpinnerModule],
    template: `
    <header class="page-header">
      <div class="header-title-group">
        <p class="eyebrow">Estoque / Cadastro</p>
        <h1>{{ productId() ? 'Editar Produto' : 'Cadastrar Novo Produto' }}</h1>
      </div>
      <div class="header-actions">
        <a mat-button routerLink="/produtos">← Voltar para Lista</a>
      </div>
    </header>

    <mat-card class="form-card">
      <form [formGroup]="form" (ngSubmit)="submit()">
        <mat-form-field appearance="outline" class="full-width">
          <mat-label>Código do Produto (SKU / Identificador)</mat-label>
          <input matInput formControlName="codigo" maxlength="64" placeholder="Ex: PROD-001" />
          @if (form.controls.codigo.pending) { <mat-hint>Verificando disponibilidade de código…</mat-hint> }
          @if (form.controls.codigo.hasError('codigoDuplicado')) { <mat-error>Este código já está cadastrado no sistema.</mat-error> }
          @if (form.controls.codigo.hasError('validacaoIndisponivel')) { <mat-error>Não foi possível verificar o código no servidor.</mat-error> }
          @if (form.controls.codigo.hasError('required')) { <mat-error>O código é obrigatório.</mat-error> }
        </mat-form-field>

        <mat-form-field appearance="outline" class="full-width">
          <mat-label>Descrição do Produto</mat-label>
          <input matInput formControlName="descricao" maxlength="255" placeholder="Ex: Parafuso Sextavado Aço Inox 8mm" />
          @if (form.controls.descricao.hasError('required')) { <mat-error>A descrição é obrigatória.</mat-error> }
        </mat-form-field>

        <mat-form-field appearance="outline" class="full-width">
          <mat-label>Saldo em Estoque</mat-label>
          <input matInput type="number" min="0" step="1" formControlName="saldo" />
          @if (form.controls.saldo.hasError('min')) { <mat-error>O saldo deve ser zero ou positivo.</mat-error> }
          @if (productId()) { <mat-hint>O saldo só é debitado automaticamente ao emitir/imprimir notas fiscais.</mat-hint> }
        </mat-form-field>

        @if (errorMessage()) {
          <div class="error-panel" role="alert">
            <span>⚠️ {{ errorMessage() }}</span>
          </div>
        }

        <div class="form-actions">
          <a mat-button routerLink="/produtos">Cancelar</a>
          <button mat-flat-button class="btn-primary" type="submit" [disabled]="saving() || form.pending">
            @if (saving()) { <mat-spinner diameter="20" /> } @else { Salvar Produto }
          </button>
        </div>
      </form>
    </mat-card>
  `,
    changeDetection: ChangeDetectionStrategy.OnPush
})
export class ProdutoFormComponent implements OnInit, OnDestroy {
  readonly productId = signal<string | null>(null);
  readonly saving = signal(false);
  readonly errorMessage = signal<string | null>(null);
  readonly form = new FormGroup({
    codigo: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(64)] }),
    descricao: new FormControl('', { nonNullable: true, validators: [Validators.required, Validators.maxLength(255)] }),
    saldo: new FormControl(0, { nonNullable: true, validators: [Validators.required, Validators.min(0)] }),
  });
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly service = inject(ProdutosService);
  private readonly codeValidator = inject(ProdutoCodeValidator);
  private readonly snackBar = inject(MatSnackBar);
  private readonly destroyRef = inject(DestroyRef);
  private version = 1;

  ngOnInit(): void {
    this.route.paramMap.pipe(
      map((params) => params.get('id')),
      switchMap((id) => {
        this.productId.set(id);
        this.form.controls.codigo.setAsyncValidators((control) => this.codeValidator.validate(control, id ?? undefined));
        this.form.controls.saldo[id ? 'disable' : 'enable']({ emitEvent: false });
        return id ? this.service.getById(id) : of(null);
      }),
      catchError((error: unknown) => {
        this.errorMessage.set(this.isServiceUnavailable(error) ? null : this.describeError(error));
        return EMPTY;
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((produto) => produto && this.populate(produto));
  }

  ngOnDestroy(): void {
    this.form.disable({ emitEvent: false });
  }

  submit(): void {
    this.form.markAllAsTouched();
    if (this.form.invalid || this.form.pending || this.saving()) {
      return;
    }
    const value = this.form.getRawValue();
    const id = this.productId();
    const operation = id
      ? this.service.update(id, { codigo: value.codigo, descricao: value.descricao, expectedVersion: this.version })
      : this.service.create({ codigo: value.codigo, descricao: value.descricao, saldo: value.saldo });

    this.saving.set(true);
    this.errorMessage.set(null);
    operation.pipe(
      catchError((error: unknown) => {
        this.errorMessage.set(this.isServiceUnavailable(error) ? null : this.describeError(error));
        return EMPTY;
      }),
      finalize(() => this.saving.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(() => {
      this.snackBar.open('Produto salvo com sucesso.', 'Fechar', { duration: 3500 });
      void this.router.navigate(['/produtos']);
    });
  }

  private populate(produto: Produto): void {
    this.version = produto.version;
    this.form.patchValue({ codigo: produto.codigo, descricao: produto.descricao, saldo: produto.saldo });
    this.form.controls.codigo.updateValueAndValidity();
  }

  private describeError(error: unknown): string {
    return error instanceof HttpErrorResponse && error.error?.detail
      ? String(error.error.detail)
      : 'Não foi possível salvar o produto.';
  }

  private isServiceUnavailable(error: unknown): boolean {
    return error instanceof HttpErrorResponse && error.status === 503;
  }
}
