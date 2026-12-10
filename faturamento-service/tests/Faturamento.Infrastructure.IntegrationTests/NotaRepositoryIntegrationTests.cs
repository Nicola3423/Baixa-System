using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Infrastructure.Persistence;
using Faturamento.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.IntegrationTests;

public sealed class NotaRepositoryIntegrationTests
{
    [PostgresFact]
    public async Task CrudEPaginacaoKeyset_SaoTransacionaisECarregamItensSemNPlusUm()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var primeiroId = Guid.NewGuid();
        var segundoId = Guid.NewGuid();
        await using var gerenciador = DatabaseManager.Criar(stringConexao);

        try
        {
            var primeira = await CriarAsync(gerenciador, primeiroId, "CRUD-1");
            var segunda = await CriarAsync(gerenciador, segundoId, "CRUD-2");
            Assert.True(primeira.EhSucesso);
            Assert.True(segunda.EhSucesso);
            Assert.True(segunda.Valor!.Numero > primeira.Valor!.Numero);

            await using (var contexto = CriarContexto(gerenciador))
            {
                var repositorio = new EfNotaRepository(contexto);
                var listadas = await repositorio.ListarAsync(
                    antesDoNumero: null,
                    quantidade: 2,
                    CancellationToken.None);

                Assert.True(listadas.EhSucesso);
                Assert.Equal([segundoId, primeiroId], listadas.Valor!.Select(nota => nota.Id));
                Assert.All(listadas.Valor!, nota => Assert.Single(nota.Itens));
            }

            var agora = DateTimeOffset.UtcNow;
            var substituto = ItemNota.Restaurar(
                Guid.NewGuid(),
                primeiroId,
                Guid.NewGuid(),
                "CRUD-REPLACED",
                "Produto substituído",
                3,
                agora).Valor!;
            await using (var contexto = CriarContexto(gerenciador))
            {
                var repositorio = new EfNotaRepository(contexto);
                var atualizada = await repositorio.SubstituirItensAsync(
                    primeiroId,
                    [substituto],
                    agora,
                    CancellationToken.None);
                Assert.True(atualizada.EhSucesso);
                Assert.Equal("CRUD-REPLACED", Assert.Single(atualizada.Valor!.Itens).ProdutoCodigo);
            }

            await using (var contexto = CriarContexto(gerenciador))
            {
                var repositorio = new EfNotaRepository(contexto);
                var excluida = await repositorio.ExcluirAsync(primeiroId, CancellationToken.None);
                Assert.True(excluida.EhSucesso);
                var ausente = await repositorio.ObterPorIdAsync(primeiroId, CancellationToken.None);
                Assert.True(ausente.EhFalha);
            }
        }
        finally
        {
            await LimparAsync(stringConexao, primeiroId, segundoId);
        }
    }

    private static async Task<Resultado<NotaFiscal>> CriarAsync(
        DatabaseManager gerenciador,
        Guid notaId,
        string codigo)
    {
        var agora = DateTimeOffset.UtcNow;
        var item = ItemNota.Restaurar(
            Guid.NewGuid(),
            notaId,
            Guid.NewGuid(),
            codigo,
            "Produto de integração",
            1,
            agora).Valor!;
        await using var contexto = CriarContexto(gerenciador);
        return await new EfNotaRepository(contexto).CriarAsync(
            notaId,
            [item],
            agora,
            CancellationToken.None);
    }

    private static FaturamentoDbContext CriarContexto(DatabaseManager gerenciador)
    {
        var opcoes = new DbContextOptionsBuilder<FaturamentoDbContext>()
            .UseNpgsql(gerenciador.FonteDados, npgsql => npgsql.CommandTimeout(5))
            .Options;
        return new FaturamentoDbContext(opcoes);
    }

    private static async Task LimparAsync(
        string stringConexao,
        params Guid[] idsNotas)
    {
        const string sqlIdempotencia =
            "DELETE FROM idempotency_keys WHERE resource_id = ANY($1::uuid[]);";
        const string sqlItens =
            "DELETE FROM itens_nota_fiscal WHERE nota_fiscal_id = ANY($1::uuid[]);";
        const string sqlNotas =
            "DELETE FROM notas_fiscais WHERE id = ANY($1::uuid[]);";

        await using var conexao = new NpgsqlConnection(stringConexao);
        await conexao.OpenAsync();
        await using var transacao = await conexao.BeginTransactionAsync();
        foreach (var sql in new[] { sqlIdempotencia, sqlItens, sqlNotas })
        {
            await using var comando = new NpgsqlCommand(sql, conexao, transacao);
            comando.Parameters.AddWithValue(NpgsqlDbType.Array | NpgsqlDbType.Uuid, idsNotas);
            await comando.ExecuteNonQueryAsync();
        }

        await transacao.CommitAsync();
    }
}
