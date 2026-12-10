export type StatusNF = 'ABERTA' | 'FECHADA';

export interface ItemNota {
  id: string;
  produtoId: string;
  produtoCodigo: string;
  produtoDescricao: string;
  quantidade: number;
}

export interface NotaFiscal {
  id: string;
  numero: number;
  status: StatusNF;
  itens: ItemNota[];
  createdAt: string;
  updatedAt: string;
  fechadaAt: string | null;
}

export interface NotaPage {
  items: NotaFiscal[];
  nextCursor: string | null;
  hasMore: boolean;
}

export interface CreateNotaRequest {
  itens: Array<{
    produtoId: string;
    quantidade: number;
  }>;
}

export type UpdateNotaRequest = CreateNotaRequest;

export interface ImprimirNotaResponse {
  id: string;
  numero: number;
  status: StatusNF;
  fechadaAt: string | null;
}
