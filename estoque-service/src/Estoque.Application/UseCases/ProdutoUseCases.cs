using Estoque.Application.DTOs;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Domain.ValueObjects;

namespace Estoque.Application.UseCases;

public sealed class ProdutoUseCases
{
    public const int TamanhoPadraoPagina = 20;
    public const int TamanhoMaximoPagina = 100;

    private readonly IProdutoRepository _repositorio;
    private readonly TimeProvider _provedorTempo;

    public ProdutoUseCases(IProdutoRepository repositorio, TimeProvider provedorTempo)
    {
        _repositorio = repositorio;
        _provedorTempo = provedorTempo;
    }

    public async Task<Resultado<ProdutoDto>> CriarAsync(
        CriarProdutoCommand comando,
        CancellationToken cancellationToken)
    {
        var produto = Produto.Criar(comando.Codigo, comando.Descricao, comando.Saldo, _provedorTempo);
        if (produto.EhFalha)
        {
            return Resultado<ProdutoDto>.Falha(produto.Erro);
        }

        var criado = await _repositorio.CriarAsync(produto.Valor!, cancellationToken).ConfigureAwait(false);
        return Mapear(criado);
    }

    public async Task<Resultado<ProdutoDto>> ObterPorIdAsync(Guid id, CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return Resultado<ProdutoDto>.Falha(ErrosDominio.IdProdutoInvalido);
        }

        var produto = await _repositorio.ObterPorIdAsync(id, cancellationToken).ConfigureAwait(false);
        return Mapear(produto);
    }

    public async Task<Resultado<ResolverProdutosDto>> ResolverAtivosAsync(
        ResolverProdutosCommand comando,
        CancellationToken cancellationToken)
    {
        if (comando.ProdutoIds is null || comando.ProdutoIds.Count == 0)
        {
            return Resultado<ResolverProdutosDto>.Falha(ErrosDominio.ConsultaProdutosVazia);
        }

        if (comando.ProdutoIds.Count > TamanhoMaximoPagina)
        {
            return Resultado<ResolverProdutosDto>.Falha(ErrosDominio.LimiteConsultaProdutosExcedido);
        }

        if (comando.ProdutoIds.Any(id => id == Guid.Empty))
        {
            return Resultado<ResolverProdutosDto>.Falha(ErrosDominio.IdProdutoInvalido);
        }

        if (comando.ProdutoIds.Distinct().Count() != comando.ProdutoIds.Count)
        {
            return Resultado<ResolverProdutosDto>.Falha(ErrosDominio.ProdutoDuplicadoNaConsulta);
        }

        var resolvidos = await _repositorio.ResolverAtivosPorIdsAsync(
            comando.ProdutoIds,
            cancellationToken).ConfigureAwait(false);
        if (resolvidos.EhFalha)
        {
            return Resultado<ResolverProdutosDto>.Falha(resolvidos.Erro);
        }

        return Resultado<ResolverProdutosDto>.Sucesso(new ResolverProdutosDto(
            resolvidos.Valor!
                .Select(produto => new ProdutoSnapshotDto(
                    produto.Id,
                    produto.Codigo.Valor,
                    produto.Descricao.Valor))
                .ToArray()));
    }

    public async Task<Resultado<ProdutoPageDto>> ListarAsync(
        ListarProdutosQuery consulta,
        CancellationToken cancellationToken)
    {
        if (consulta.Limite is < 1 or > TamanhoMaximoPagina)
        {
            return Resultado<ProdutoPageDto>.Falha(ErrosDominio.TamanhoPaginaInvalido);
        }

        var cursor = CursorCodec.Decodificar(consulta.Cursor);
        if (cursor.EhFalha)
        {
            return Resultado<ProdutoPageDto>.Falha(cursor.Erro);
        }

        var listados = await _repositorio
            .ListarAtivosAsync(cursor.Valor, consulta.Limite + 1, cancellationToken)
            .ConfigureAwait(false);
        if (listados.EhFalha)
        {
            return Resultado<ProdutoPageDto>.Falha(listados.Erro);
        }

        var possuiMais = listados.Valor!.Count > consulta.Limite;
        var itensPagina = listados.Valor.Take(consulta.Limite).ToArray();
        var proximoCursor = possuiMais && itensPagina.Length > 0
            ? CursorCodec.Codificar(itensPagina[^1].Codigo)
            : null;

        return Resultado<ProdutoPageDto>.Sucesso(new ProdutoPageDto(
            itensPagina.Select(ParaDto).ToArray(),
            proximoCursor,
            possuiMais));
    }

    public async Task<Resultado<ProdutoDto>> AtualizarAsync(
        AtualizarProdutoCommand comando,
        CancellationToken cancellationToken)
    {
        if (comando.Id == Guid.Empty)
        {
            return Resultado<ProdutoDto>.Falha(ErrosDominio.IdProdutoInvalido);
        }

        if (comando.VersaoEsperada <= 0)
        {
            return Resultado<ProdutoDto>.Falha(ErrosDominio.VersaoInvalida);
        }

        var codigo = ProdutoCodigo.Criar(comando.Codigo);
        if (codigo.EhFalha)
        {
            return Resultado<ProdutoDto>.Falha(codigo.Erro);
        }

        var descricao = ProdutoDescricao.Criar(comando.Descricao);
        if (descricao.EhFalha)
        {
            return Resultado<ProdutoDto>.Falha(descricao.Erro);
        }

        var atualizado = await _repositorio.AtualizarDetalhesAsync(
            comando.Id,
            codigo.Valor!,
            descricao.Valor!,
            comando.VersaoEsperada,
            cancellationToken).ConfigureAwait(false);

        return Mapear(atualizado);
    }

    public async Task<Resultado<ProdutoDto>> AtualizarSaldoAsync(
        AtualizarSaldoCommand comando,
        CancellationToken cancellationToken)
    {
        if (comando.Id == Guid.Empty)
        {
            return Resultado<ProdutoDto>.Falha(ErrosDominio.IdProdutoInvalido);
        }

        if (comando.VersaoEsperada <= 0)
        {
            return Resultado<ProdutoDto>.Falha(ErrosDominio.VersaoInvalida);
        }

        if (comando.Quantidade <= 0)
        {
            return Resultado<ProdutoDto>.Falha(ErrosDominio.QuantidadeBaixaInvalida);
        }

        var atualizado = await _repositorio.AtualizarSaldoAsync(
            comando.Id,
            comando.VersaoEsperada,
            comando.Quantidade,
            cancellationToken).ConfigureAwait(false);

        return Mapear(atualizado);
    }

    public Task<Resultado> ExcluirAsync(ExcluirProdutoCommand comando, CancellationToken cancellationToken)
    {
        if (comando.Id == Guid.Empty)
        {
            return Task.FromResult(Resultado.Falha(ErrosDominio.IdProdutoInvalido));
        }

        if (comando.VersaoEsperada <= 0)
        {
            return Task.FromResult(Resultado.Falha(ErrosDominio.VersaoInvalida));
        }

        return _repositorio.ExcluirLogicamenteAsync(comando.Id, comando.VersaoEsperada, cancellationToken);
    }

    private static Resultado<ProdutoDto> Mapear(Resultado<Produto> resultado) => resultado.EhSucesso
        ? Resultado<ProdutoDto>.Sucesso(ParaDto(resultado.Valor!))
        : Resultado<ProdutoDto>.Falha(resultado.Erro);

    private static ProdutoDto ParaDto(Produto produto) => new(
        produto.Id,
        produto.Codigo.Valor,
        produto.Descricao.Valor,
        produto.Saldo,
        produto.Versao,
        produto.CriadoEm,
        produto.AtualizadoEm);
}
