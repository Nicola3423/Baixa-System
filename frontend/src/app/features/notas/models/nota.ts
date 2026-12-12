export type StatusNF = 'ABERTA' | 'FECHADA';
export type StatusImpressao = 'PENDENTE' | 'PROCESSANDO' | 'CONCLUIDA' | 'FALHA';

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
  notaId: string;
  operacaoId: string;
  numero: number;
  status: 'PROCESSANDO' | StatusNF;
  fechadaAt: string | null;
  correlationId: string;
}

export interface StatusImpressaoNota {
  notaId: string;
  numero: number;
  statusNota: StatusNF;
  statusImpressao: StatusImpressao;
  fechadaAt: string | null;
  erroCodigo: string | null;
  erroMensagem: string | null;
}
