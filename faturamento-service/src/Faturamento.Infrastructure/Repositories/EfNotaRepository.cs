using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Faturamento.Infrastructure.Repositories;

public sealed class EfNotaRepository : INotaRepository
{
    private readonly FaturamentoDbContext _dbContext;

    public EfNotaRepository(FaturamentoDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Resultado<NotaFiscal>> CriarAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        var linha = new NotaFiscalRegistro
        {
            Id = id,
            Status = StatusNF.Aberta.ParaValorBanco(),
            CriadoEm = agora,
            AtualizadoEm = agora,
        };
        foreach (var item in itens)
        {
            linha.Itens.Add(ParaRegistro(item));
        }

        _dbContext.NotasFiscais.Add(linha);
        await _dbContext.SaveChangesAsync(tokenLimite).ConfigureAwait(false);
        return Restaurar(linha, linha.Itens);
    }, cancellationToken);

    public Task<Resultado<NotaFiscal>> ObterPorIdAsync(
        Guid id,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        var linha = await _dbContext.NotasFiscais
            .AsNoTracking()
            .SingleOrDefaultAsync(nota => nota.Id == id, tokenLimite)
            .ConfigureAwait(false);
        if (linha is null)
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada);
        }

        var itens = await CarregarItensAsync([id], tokenLimite).ConfigureAwait(false);
        return Restaurar(linha, itens);
    }, cancellationToken);

    public Task<Resultado<IReadOnlyList<NotaFiscal>>> ListarAsync(
        long? antesDoNumero,
        int quantidade,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        var consulta = _dbContext.NotasFiscais.AsNoTracking();
        if (antesDoNumero.HasValue)
        {
            consulta = consulta.Where(nota => nota.Numero < antesDoNumero.Value);
        }

        var linhas = await consulta
            .OrderByDescending(nota => nota.Numero)
            .Take(quantidade)
            .ToArrayAsync(tokenLimite)
            .ConfigureAwait(false);
        if (linhas.Length == 0)
        {
            return Resultado<IReadOnlyList<NotaFiscal>>.Sucesso([]);
        }

        var linhasItens = await CarregarItensAsync(
            linhas.Select(nota => nota.Id).ToArray(),
            tokenLimite).ConfigureAwait(false);
        var porNota = linhasItens.ToLookup(item => item.NotaFiscalId);

        var notas = new List<NotaFiscal>(linhas.Length);
        foreach (var linha in linhas)
        {
            var restaurada = Restaurar(linha, porNota[linha.Id]);
            if (restaurada.EhFalha)
            {
                return Resultado<IReadOnlyList<NotaFiscal>>.Falha(restaurada.Erro);
            }

            notas.Add(restaurada.Valor!);
        }

        return Resultado<IReadOnlyList<NotaFiscal>>.Sucesso(notas);
    }, cancellationToken);

    public Task<Resultado<NotaFiscal>> SubstituirItensAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        await using var transacao = await _dbContext.Database
            .BeginTransactionAsync(tokenLimite).ConfigureAwait(false);

        var linha = await CarregarNotaParaMutacaoAsync(id, tokenLimite).ConfigureAwait(false);
        if (linha.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(linha.Erro);
        }

        await _dbContext.ItensNotaFiscal
            .Where(item => item.NotaFiscalId == id)
            .ExecuteDeleteAsync(tokenLimite)
            .ConfigureAwait(false);
        var linhasItens = itens.Select(ParaRegistro).ToArray();
        _dbContext.ItensNotaFiscal.AddRange(linhasItens);
        linha.Valor!.AtualizadoEm = agora;
        await _dbContext.SaveChangesAsync(tokenLimite).ConfigureAwait(false);
        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Restaurar(linha.Valor, linhasItens);
    }, cancellationToken);

    public Task<Resultado> ExcluirAsync(
        Guid id,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(async tokenLimite =>
    {
        await using var transacao = await _dbContext.Database
            .BeginTransactionAsync(tokenLimite).ConfigureAwait(false);

        var linha = await CarregarNotaParaMutacaoAsync(id, tokenLimite).ConfigureAwait(false);
        if (linha.EhFalha)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado.Falha(linha.Erro);
        }

        await _dbContext.ItensNotaFiscal
            .Where(item => item.NotaFiscalId == id)
            .ExecuteDeleteAsync(tokenLimite)
            .ConfigureAwait(false);
        _dbContext.NotasFiscais.Remove(linha.Valor!);
        await _dbContext.SaveChangesAsync(tokenLimite).ConfigureAwait(false);
        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado.Sucesso();
    }, cancellationToken);

    private async Task<Resultado<NotaFiscalRegistro>> CarregarNotaParaMutacaoAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var linha = await _dbContext.NotasFiscais
            .FromSqlInterpolated($"""SELECT id, numero, status, created_at, updated_at, fechada_at FROM notas_fiscais WHERE id = {id} FOR UPDATE""")
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (linha is null)
        {
            return Resultado<NotaFiscalRegistro>.Falha(ErrosDominio.NotaNaoEncontrada);
        }

        if (!string.Equals(linha.Status, "ABERTA", StringComparison.Ordinal))
        {
            return Resultado<NotaFiscalRegistro>.Falha(ErrosDominio.NotaFechadaImutavel);
        }

        if (await PossuiReservaImpressaoAtivaAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return Resultado<NotaFiscalRegistro>.Falha(ErrosDominio.ImpressaoNotaEmAndamento);
        }

        return Resultado<NotaFiscalRegistro>.Sucesso(linha);
    }

    private async Task<ItemNotaRegistro[]> CarregarItensAsync(
        IReadOnlyCollection<Guid> idsNotas,
        CancellationToken cancellationToken) =>
        await _dbContext.ItensNotaFiscal
            .AsNoTracking()
            .Where(item => idsNotas.Contains(item.NotaFiscalId))
            .OrderBy(item => item.NotaFiscalId)
            .ThenBy(item => item.Id)
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

    private Task<bool> PossuiReservaImpressaoAtivaAsync(
        Guid id,
        CancellationToken cancellationToken) =>
        _dbContext.ChavesIdempotencia
            .AsNoTracking()
            .AnyAsync(chave =>
                chave.Escopo == ImprimirNotaAsyncUseCase.EscopoIdempotencia &&
                chave.RecursoId == id &&
                chave.Status == "PROCESSING",
                cancellationToken);

    private static ItemNotaRegistro ParaRegistro(ItemNota item) => new()
    {
        Id = item.Id,
        NotaFiscalId = item.NotaFiscalId,
        ProdutoId = item.ProdutoId,
        ProdutoCodigo = item.ProdutoCodigo,
        ProdutoDescricao = item.ProdutoDescricao,
        Quantidade = item.Quantidade,
        CriadoEm = item.CriadoEm,
    };

    private static Resultado<NotaFiscal> Restaurar(
        NotaFiscalRegistro linha,
        IEnumerable<ItemNotaRegistro> linhasItens)
    {
        if (!StatusNFStorage.TentarInterpretar(linha.Status, out var status))
        {
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }

        var itens = new List<ItemNota>();
        foreach (var linhaItem in linhasItens)
        {
            var item = ItemNota.Restaurar(
                linhaItem.Id,
                linhaItem.NotaFiscalId,
                linhaItem.ProdutoId,
                linhaItem.ProdutoCodigo,
                linhaItem.ProdutoDescricao,
                linhaItem.Quantidade,
                linhaItem.CriadoEm);
            if (item.EhFalha)
            {
                return Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
            }

            itens.Add(item.Valor!);
        }

        var nota = NotaFiscal.Restaurar(
            linha.Id,
            linha.Numero,
            status,
            itens,
            linha.CriadoEm,
            linha.AtualizadoEm,
            linha.FechadaEm);
        return nota.EhSucesso
            ? nota
            : Resultado<NotaFiscal>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
    }
}
