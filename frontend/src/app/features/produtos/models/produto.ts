export interface Produto {
  id: string;
  codigo: string;
  descricao: string;
  saldo: number;
  version: number;
  createdAt: string;
  updatedAt: string;
}

export interface ProdutoPage {
  items: Produto[];
  nextCursor: string | null;
  hasMore: boolean;
}

export interface CreateProdutoRequest {
  codigo: string;
  descricao: string;
  saldo: number;
}

export interface UpdateProdutoRequest {
  codigo: string;
  descricao: string;
  expectedVersion: number;
}
