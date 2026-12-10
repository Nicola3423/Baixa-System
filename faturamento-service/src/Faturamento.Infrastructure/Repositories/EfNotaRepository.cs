using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
using Faturamento.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Faturamento.Infrastructure.Repositories;

public sealed class EfNotaRepository : INotaRepository
{
    private const int TempoLimiteConsultaSegundos = 5;
    private readonly FaturamentoDbContext _dbContext;

    public EfNotaRepository(FaturamentoDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Resultado<NotaFiscal>> CriarAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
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
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        // LINQ 1: consulta somente leitura da nota fiscal. AsNoTracking evita custo de rastreamento.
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
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        // LINQ 2: paginação keyset pelo número sequencial único e imutável.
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

        // LINQ 3: consulta única em lote para os itens de toda a página, evitando N+1.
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
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        await using var transacao = await _dbContext.Database
            .BeginTransactionAsync(tokenLimite).ConfigureAwait(false);

        var linha = await _dbContext.NotasFiscais
            .FromSqlInterpolated($"""SELECT id, numero, status, created_at, updated_at, fechada_at FROM notas_fiscais WHERE id = {id} FOR UPDATE""")
            .SingleOrDefaultAsync(tokenLimite)
            .ConfigureAwait(false);
        if (linha is null)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada);
        }

        if (!string.Equals(linha.Status, "ABERTA", StringComparison.Ordinal))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.NotaFechadaImutavel);
        }

        if (await PossuiReservaImpressaoAtivaAsync(id, tokenLimite).ConfigureAwait(false))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<NotaFiscal>.Falha(ErrosDominio.ImpressaoNotaEmAndamento);
        }

        await _dbContext.ItensNotaFiscal
            .Where(item => item.NotaFiscalId == id)
            .ExecuteDeleteAsync(tokenLimite)
            .ConfigureAwait(false);
        var linhasItens = itens.Select(ParaRegistro).ToArray();
        _dbContext.ItensNotaFiscal.AddRange(linhasItens);
        linha.AtualizadoEm = agora;
        await _dbContext.SaveChangesAsync(tokenLimite).ConfigureAwait(false);
        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Restaurar(linha, linhasItens);
    }, cancellationToken);

    public Task<Resultado> ExcluirAsync(
        Guid id,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        await using var transacao = await _dbContext.Database
            .BeginTransactionAsync(tokenLimite).ConfigureAwait(false);
        var linha = await _dbContext.NotasFiscais
            .FromSqlInterpolated($"""SELECT id, numero, status, created_at, updated_at, fechada_at FROM notas_fiscais WHERE id = {id} FOR UPDATE""")
            .SingleOrDefaultAsync(tokenLimite)
            .ConfigureAwait(false);
        if (linha is null)
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado.Falha(ErrosDominio.NotaNaoEncontrada);
        }

        if (!string.Equals(linha.Status, "ABERTA", StringComparison.Ordinal))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado.Falha(ErrosDominio.NotaFechadaImutavel);
        }

        if (await PossuiReservaImpressaoAtivaAsync(id, tokenLimite).ConfigureAwait(false))
        {
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado.Falha(ErrosDominio.ImpressaoNotaEmAndamento);
        }

        await _dbContext.ItensNotaFiscal
            .Where(item => item.NotaFiscalId == id)
            .ExecuteDeleteAsync(tokenLimite)
            .ConfigureAwait(false);
        _dbContext.NotasFiscais.Remove(linha);
        await _dbContext.SaveChangesAsync(tokenLimite).ConfigureAwait(false);
        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Resultado.Sucesso();
    }, cancellationToken);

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
        CancellationToken cancellationToken)
    {
        return _dbContext.ChavesIdempotencia
            .AsNoTracking()
            .AnyAsync(chave =>
                chave.Escopo == ImprimirNotaUseCase.EscopoIdempotencia &&
                chave.RecursoId == id &&
                chave.Status == "PROCESSING",
                cancellationToken);
    }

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

    private static async Task<Resultado<T>> ExecutarAsync<T>(
        Func<CancellationToken, Task<Resultado<T>>> operacao,
        CancellationToken cancellationToken)
    {
        using var tempoLimite = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        tempoLimite.CancelAfter(TimeSpan.FromSeconds(TempoLimiteConsultaSegundos));
        try
        {
            return await operacao(tempoLimite.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Resultado<T>.Falha(ErrosDominio.RequisicaoCancelada);
        }
        catch (OperationCanceledException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (DbUpdateException excecao) when (excecao.InnerException is PostgresException)
        {
            return Resultado<T>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }
        catch (TimeoutException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException excecao) when (ContemTempoLimite(excecao))
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
    }

    private static async Task<Resultado> ExecutarAsync(
        Func<CancellationToken, Task<Resultado>> operacao,
        CancellationToken cancellationToken)
    {
        var encapsulado = await ExecutarAsync(async token =>
        {
            var resultado = await operacao(token).ConfigureAwait(false);
            return resultado.EhSucesso
                ? Resultado<bool>.Sucesso(true)
                : Resultado<bool>.Falha(resultado.Erro);
        }, cancellationToken).ConfigureAwait(false);
        return encapsulado.EhSucesso ? Resultado.Sucesso() : Resultado.Falha(encapsulado.Erro);
    }

    private static bool ContemTempoLimite(Exception excecao)
    {
        for (Exception? atual = excecao; atual is not null; atual = atual.InnerException)
        {
            if (atual is TimeoutException)
            {
                return true;
            }
        }

        return false;
    }
}
