using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Domain.Repositories;
using Estoque.Domain.ValueObjects;
using Estoque.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Estoque.Infrastructure.Repositories;

public sealed class EfProdutoRepository : IProdutoRepository
{
    private const int TempoLimiteConsultaSegundos = 5;
    private const int TamanhoMaximoPaginaRepositorio = 101;
    private const string CodigoSqlBloqueioIndisponivel = "55P03";

    private readonly EstoqueDbContext _dbContext;

    public EfProdutoRepository(EstoqueDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public Task<Resultado<Produto>> CriarAsync(
        Produto produto,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        var registro = ParaRegistro(produto);
        _dbContext.Produtos.Add(registro);
        await _dbContext.SaveChangesAsync(tokenLimite).ConfigureAwait(false);
        return Mapear(registro);
    }, cancellationToken);

    public Task<Resultado<Produto>> ObterPorIdAsync(
        Guid id,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        var registro = await _dbContext.Produtos
            .AsNoTracking()
            .SingleOrDefaultAsync(produto => produto.Id == id, tokenLimite)
            .ConfigureAwait(false);
        return registro is null
            ? Resultado<Produto>.Falha(ErrosDominio.ProdutoNaoEncontrado)
            : Mapear(registro);
    }, cancellationToken);

    public Task<Resultado<IReadOnlyList<Produto>>> ResolverAtivosPorIdsAsync(
        IReadOnlyCollection<Guid> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0 || ids.Any(id => id == Guid.Empty))
        {
            return Task.FromResult(
                Resultado<IReadOnlyList<Produto>>.Falha(ErrosDominio.IdProdutoInvalido));
        }

        var idsSolicitados = ids.ToArray();
        return ExecutarAsync<IReadOnlyList<Produto>>(async tokenLimite =>
        {
            // O LINQ traduz Contains(Guid[]) para PostgreSQL ANY, mantendo uma única
            // consulta em lote. A projeção final restaura a ordem solicitada.
            var registros = await _dbContext.Produtos
                .AsNoTracking()
                .Where(produto => idsSolicitados.Contains(produto.Id))
                .ToListAsync(tokenLimite)
                .ConfigureAwait(false);
            if (registros.Count != idsSolicitados.Length)
            {
                return Resultado<IReadOnlyList<Produto>>.Falha(ErrosDominio.ConsultaProdutosIncompleta);
            }

            var porId = registros.ToDictionary(produto => produto.Id);
            var produtos = new List<Produto>(idsSolicitados.Length);
            foreach (var idSolicitado in idsSolicitados)
            {
                if (!porId.TryGetValue(idSolicitado, out var registro))
                {
                    return Resultado<IReadOnlyList<Produto>>.Falha(
                        ErrosDominio.ConsultaProdutosIncompleta);
                }

                var mapeado = Mapear(registro);
                if (mapeado.EhFalha)
                {
                    return Resultado<IReadOnlyList<Produto>>.Falha(mapeado.Erro);
                }

                produtos.Add(mapeado.Valor!);
            }

            return Resultado<IReadOnlyList<Produto>>.Sucesso(produtos);
        }, cancellationToken);
    }

    public Task<Resultado<IReadOnlyList<Produto>>> ListarAtivosAsync(
        ProdutoCodigo? aposCodigo,
        int quantidade,
        CancellationToken cancellationToken)
    {
        if (quantidade is < 1 or > TamanhoMaximoPaginaRepositorio)
        {
            return Task.FromResult(
                Resultado<IReadOnlyList<Produto>>.Falha(ErrosDominio.TamanhoPaginaInvalido));
        }

        return ExecutarAsync<IReadOnlyList<Produto>>(async tokenLimite =>
        {
            var consulta = _dbContext.Produtos.AsNoTracking();
            if (aposCodigo is not null)
            {
                consulta = consulta.Where(produto =>
                    string.Compare(produto.Codigo, aposCodigo.Valor) > 0);
            }

            // deleted_at é aplicado pelo filtro global e omitido da projeção
            // para coincidir exatamente com o covering index.
            var linhas = await consulta
                .OrderBy(produto => produto.Codigo)
                .Take(quantidade)
                .Select(produto => new LinhaProdutoAtivo(
                    produto.Id,
                    produto.Codigo,
                    produto.Descricao,
                    produto.Saldo,
                    produto.Versao,
                    produto.CriadoEm,
                    produto.AtualizadoEm))
                .ToListAsync(tokenLimite)
                .ConfigureAwait(false);

            var produtos = new List<Produto>(linhas.Count);
            foreach (var linha in linhas)
            {
                var mapeado = Produto.Restaurar(
                    linha.Id,
                    linha.Codigo,
                    linha.Descricao,
                    linha.Saldo,
                    linha.Versao,
                    linha.CriadoEm,
                    linha.AtualizadoEm,
                    excluidoEm: null);
                if (mapeado.EhFalha)
                {
                    return Resultado<IReadOnlyList<Produto>>.Falha(mapeado.Erro);
                }

                produtos.Add(mapeado.Valor!);
            }

            return Resultado<IReadOnlyList<Produto>>.Sucesso(produtos);
        }, cancellationToken);
    }

    public Task<Resultado<Produto>> AtualizarDetalhesAsync(
        Guid id,
        ProdutoCodigo codigo,
        ProdutoDescricao descricao,
        long versaoEsperada,
        CancellationToken cancellationToken) => ExecutarAsync(async tokenLimite =>
    {
        await using var transacao = await _dbContext.Database
            .BeginTransactionAsync(tokenLimite)
            .ConfigureAwait(false);
        var agora = DateTimeOffset.UtcNow;
        var afetados = await _dbContext.Produtos
            .Where(produto => produto.Id == id && produto.Versao == versaoEsperada)
            .ExecuteUpdateAsync(campos => campos
                .SetProperty(produto => produto.Codigo, codigo.Valor)
                .SetProperty(produto => produto.Descricao, descricao.Valor)
                .SetProperty(produto => produto.Versao, produto => produto.Versao + 1)
                .SetProperty(produto => produto.AtualizadoEm, agora), tokenLimite)
            .ConfigureAwait(false);

        if (afetados != 1)
        {
            var erro = await DiagnosticarFalhaMutacaoAsync(
                id,
                versaoEsperada,
                saldoMinimo: null,
                tokenLimite).ConfigureAwait(false);
            await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<Produto>.Falha(erro);
        }

        var atualizado = await _dbContext.Produtos
            .AsNoTracking()
            .SingleAsync(produto => produto.Id == id, tokenLimite)
            .ConfigureAwait(false);
        await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
        return Mapear(atualizado);
    }, cancellationToken);

    public Task<Resultado<Produto>> AtualizarSaldoAsync(
        Guid id,
        long versaoEsperada,
        int quantidade,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return Task.FromResult(Resultado<Produto>.Falha(ErrosDominio.IdProdutoInvalido));
        }

        if (versaoEsperada <= 0)
        {
            return Task.FromResult(Resultado<Produto>.Falha(ErrosDominio.VersaoInvalida));
        }

        if (quantidade <= 0)
        {
            return Task.FromResult(Resultado<Produto>.Falha(ErrosDominio.QuantidadeBaixaInvalida));
        }

        return ExecutarAsync(async tokenLimite =>
        {
            await using var transacao = await _dbContext.Database
                .BeginTransactionAsync(tokenLimite)
                .ConfigureAwait(false);
            var agora = DateTimeOffset.UtcNow;
            var afetados = await _dbContext.Produtos
                .Where(produto =>
                    produto.Id == id &&
                    produto.Versao == versaoEsperada &&
                    produto.Saldo >= quantidade)
                .ExecuteUpdateAsync(campos => campos
                    .SetProperty(produto => produto.Saldo, produto => produto.Saldo - quantidade)
                    .SetProperty(produto => produto.Versao, produto => produto.Versao + 1)
                    .SetProperty(produto => produto.AtualizadoEm, agora), tokenLimite)
                .ConfigureAwait(false);

            if (afetados != 1)
            {
                var erro = await DiagnosticarFalhaMutacaoAsync(
                    id,
                    versaoEsperada,
                    quantidade,
                    tokenLimite).ConfigureAwait(false);
                await transacao.RollbackAsync(tokenLimite).ConfigureAwait(false);
                return Resultado<Produto>.Falha(erro);
            }

            var atualizado = await _dbContext.Produtos
                .AsNoTracking()
                .SingleAsync(produto => produto.Id == id, tokenLimite)
                .ConfigureAwait(false);
            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return Mapear(atualizado);
        }, cancellationToken);
    }

    public async Task<Resultado> ExcluirLogicamenteAsync(
        Guid id,
        long versaoEsperada,
        CancellationToken cancellationToken)
    {
        var resultado = await ExecutarAsync<bool>(async tokenLimite =>
        {
            var agora = DateTimeOffset.UtcNow;
            var afetados = await _dbContext.Produtos
                .Where(produto => produto.Id == id && produto.Versao == versaoEsperada)
                .ExecuteUpdateAsync(campos => campos
                    .SetProperty(produto => produto.ExcluidoEm, agora)
                    .SetProperty(produto => produto.AtualizadoEm, agora)
                    .SetProperty(produto => produto.Versao, produto => produto.Versao + 1),
                    tokenLimite)
                .ConfigureAwait(false);
            if (afetados == 1)
            {
                return Resultado<bool>.Sucesso(true);
            }

            var erro = await DiagnosticarFalhaMutacaoAsync(
                id,
                versaoEsperada,
                saldoMinimo: null,
                tokenLimite).ConfigureAwait(false);
            return Resultado<bool>.Falha(erro);
        }, cancellationToken).ConfigureAwait(false);

        return resultado.EhSucesso
            ? Resultado.Sucesso()
            : Resultado.Falha(resultado.Erro);
    }

    private async Task<Erro> DiagnosticarFalhaMutacaoAsync(
        Guid id,
        long versaoEsperada,
        int? saldoMinimo,
        CancellationToken cancellationToken)
    {
        var atual = await _dbContext.Produtos
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(produto => produto.Id == id)
            .Select(produto => new
            {
                produto.Versao,
                produto.Saldo,
                produto.ExcluidoEm,
            })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (atual is null || atual.ExcluidoEm.HasValue)
        {
            return ErrosDominio.ProdutoNaoEncontrado;
        }

        if (atual.Versao != versaoEsperada)
        {
            return ErrosDominio.ConflitoVersao;
        }

        if (saldoMinimo.HasValue && atual.Saldo < saldoMinimo.Value)
        {
            return ErrosDominio.SaldoInsuficiente;
        }

        return ErrosDominio.AlteracaoConcorrente;
    }

    private static ProdutoRegistro ParaRegistro(Produto produto) => new()
    {
        Id = produto.Id,
        Codigo = produto.Codigo.Valor,
        Descricao = produto.Descricao.Valor,
        Saldo = produto.Saldo,
        Versao = produto.Versao,
        CriadoEm = produto.CriadoEm,
        AtualizadoEm = produto.AtualizadoEm,
        ExcluidoEm = produto.ExcluidoEm,
    };

    private static Resultado<Produto> Mapear(ProdutoRegistro registro) => Produto.Restaurar(
        registro.Id,
        registro.Codigo,
        registro.Descricao,
        registro.Saldo,
        registro.Versao,
        registro.CriadoEm,
        registro.AtualizadoEm,
        registro.ExcluidoEm);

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
        catch (DbUpdateConcurrencyException)
        {
            return Resultado<T>.Falha(ErrosDominio.AlteracaoConcorrente);
        }
        catch (Exception excecao) when (
            EncontrarExcecaoPostgres(excecao) is { } postgres &&
            postgres.SqlState == PostgresErrorCodes.UniqueViolation &&
            string.Equals(
                postgres.ConstraintName,
                "ux_produtos_codigo_ativos_covering",
                StringComparison.Ordinal))
        {
            return Resultado<T>.Falha(ErrosDominio.CodigoProdutoDuplicado);
        }
        catch (Exception excecao) when (
            EncontrarExcecaoPostgres(excecao) is { } postgres &&
            (postgres.SqlState == PostgresErrorCodes.QueryCanceled ||
             postgres.SqlState == CodigoSqlBloqueioIndisponivel))
        {
            return Resultado<T>.Falha(cancellationToken.IsCancellationRequested
                ? ErrosDominio.RequisicaoCancelada
                : ErrosDominio.TempoLimiteBanco);
        }
        catch (Exception excecao) when (
            EncontrarExcecaoPostgres(excecao) is { } postgres &&
            postgres.SqlState is PostgresErrorCodes.UniqueViolation or
                PostgresErrorCodes.CheckViolation)
        {
            return Resultado<T>.Falha(ErrosDominio.ViolacaoInvariantePersistencia);
        }
        catch (TimeoutException)
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException excecao) when (ContemTimeout(excecao))
        {
            return Resultado<T>.Falha(ErrosDominio.TempoLimiteBanco);
        }
        catch (NpgsqlException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
        catch (DbUpdateException)
        {
            return Resultado<T>.Falha(ErrosDominio.BancoIndisponivel);
        }
    }

    private static PostgresException? EncontrarExcecaoPostgres(Exception excecao)
    {
        for (Exception? atual = excecao; atual is not null; atual = atual.InnerException)
        {
            if (atual is PostgresException postgres)
            {
                return postgres;
            }
        }

        return null;
    }

    private static bool ContemTimeout(Exception excecao)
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

    private sealed record LinhaProdutoAtivo(
        Guid Id,
        string Codigo,
        string Descricao,
        int Saldo,
        long Versao,
        DateTimeOffset CriadoEm,
        DateTimeOffset AtualizadoEm);
}
