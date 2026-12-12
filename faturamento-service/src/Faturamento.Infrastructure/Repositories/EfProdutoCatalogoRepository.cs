using System.Data;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.Repositories;

/// <summary>
/// Repositório da projeção local (CQRS read model) de produtos mantida via eventos RabbitMQ.
/// </summary>
public sealed class EfProdutoCatalogoRepository : IProdutoCatalogoRepository
{
    private const string NomeConsumidorCatalogo = "faturamento.produtos-catalogo";

    private readonly FaturamentoDbContext _dbContext;
    private readonly DatabaseManager _bancoDados;

    public EfProdutoCatalogoRepository(
        FaturamentoDbContext dbContext,
        DatabaseManager bancoDados)
    {
        _dbContext = dbContext;
        _bancoDados = bancoDados;
    }

    public Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverAtivosAsync(
        IReadOnlyCollection<Guid> produtoIds,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync<IReadOnlyList<ProdutoSnapshot>>(
        async tokenLimite =>
        {
            if (produtoIds.Count == 0)
            {
                return Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso([]);
            }

            var ids = produtoIds.Distinct().ToArray();
            var encontrados = await _dbContext.ProdutosCatalogo
                .AsNoTracking()
                .Where(produto => produto.Ativo && ids.Contains(produto.Id))
                .Select(produto => new ProdutoSnapshot(produto.Id, produto.Codigo, produto.Descricao))
                .ToArrayAsync(tokenLimite)
                .ConfigureAwait(false);

            return Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso(encontrados);
        },
        cancellationToken);

    public Task<Resultado<bool>> AplicarEventoProdutoAsync(
        Guid mensagemId,
        Guid produtoId,
        string codigo,
        string descricao,
        long versao,
        bool ativo,
        string tipoEvento,
        string correlationId,
        CancellationToken cancellationToken) => PostgresErrorTranslator.ExecutarComTempoLimiteAsync(
        async tokenLimite =>
        {
            await using var conexao = await _bancoDados.AbrirConexaoAsync(tokenLimite).ConfigureAwait(false);
            await using var transacao = await conexao.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                tokenLimite).ConfigureAwait(false);

            const string sqlInbox = """
                INSERT INTO inbox_messages (message_id, consumer, event_type, correlation_id)
                VALUES ($1, $2, $3, $4)
                ON CONFLICT (message_id) DO NOTHING;
                """;
            await using (var cmdInbox = ImpressaoSqlHelper.CriarComando(sqlInbox, conexao, transacao))
            {
                ImpressaoSqlHelper.AdicionarParametro(cmdInbox, NpgsqlDbType.Uuid, mensagemId);
                ImpressaoSqlHelper.AdicionarParametro(cmdInbox, NpgsqlDbType.Varchar, NomeConsumidorCatalogo);
                ImpressaoSqlHelper.AdicionarParametro(cmdInbox, NpgsqlDbType.Varchar, tipoEvento);
                ImpressaoSqlHelper.AdicionarParametro(cmdInbox, NpgsqlDbType.Varchar, correlationId);
                if (await cmdInbox.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false) == 0)
                {
                    await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
                    return Resultado<bool>.Sucesso(false);
                }
            }

            const string sqlUpsert = """
                INSERT INTO produtos_catalogo (id, codigo, descricao, ativo, versao, atualizado_em)
                VALUES ($1, $2, $3, $4, $5, clock_timestamp())
                ON CONFLICT (id) DO UPDATE
                SET codigo = EXCLUDED.codigo,
                    descricao = EXCLUDED.descricao,
                    ativo = EXCLUDED.ativo,
                    versao = EXCLUDED.versao,
                    atualizado_em = clock_timestamp()
                WHERE produtos_catalogo.versao < EXCLUDED.versao
                   OR (produtos_catalogo.versao = EXCLUDED.versao AND produtos_catalogo.ativo AND NOT EXCLUDED.ativo);
                """;
            await using (var cmdUpsert = ImpressaoSqlHelper.CriarComando(sqlUpsert, conexao, transacao))
            {
                ImpressaoSqlHelper.AdicionarParametro(cmdUpsert, NpgsqlDbType.Uuid, produtoId);
                ImpressaoSqlHelper.AdicionarParametro(cmdUpsert, NpgsqlDbType.Varchar, codigo);
                ImpressaoSqlHelper.AdicionarParametro(cmdUpsert, NpgsqlDbType.Varchar, descricao);
                ImpressaoSqlHelper.AdicionarParametro(cmdUpsert, NpgsqlDbType.Boolean, ativo);
                ImpressaoSqlHelper.AdicionarParametro(cmdUpsert, NpgsqlDbType.Bigint, versao);
                await cmdUpsert.ExecuteNonQueryAsync(tokenLimite).ConfigureAwait(false);
            }

            await transacao.CommitAsync(tokenLimite).ConfigureAwait(false);
            return Resultado<bool>.Sucesso(true);
        },
        cancellationToken,
        capturarExcecaoDesconhecida: true);
}
