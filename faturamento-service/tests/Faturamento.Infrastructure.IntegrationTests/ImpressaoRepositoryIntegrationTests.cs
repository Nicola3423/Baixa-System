using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Infrastructure.Messaging;
using Faturamento.Infrastructure.Persistence;
using Faturamento.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Faturamento.Infrastructure.IntegrationTests;

public sealed class ImpressaoRepositoryIntegrationTests
{
    [PostgresFact]
    public async Task DatabaseManager_UsaLimitePoolNeonSemIoNaInicializacao()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();

        await using var gerenciador = DatabaseManager.Criar(stringConexao);
        var configurado = new NpgsqlConnectionStringBuilder(gerenciador.FonteDados.ConnectionString);

        Assert.Equal(5, DatabaseManager.TamanhoMaximoPool);
        Assert.Equal(5, configurado.MaxPoolSize);
        Assert.Equal(5, configurado.CommandTimeout);
        Assert.Equal("faturamento-service", configurado.ApplicationName);
        Assert.True(await gerenciador.EstaSaudavelAsync(CancellationToken.None));
    }

    [PostgresFact]
    public async Task FluxoAssincrono_SolicitaGravaOutboxBloqueiaMutacaoConcluiPorEventoEDeduplicaInbox()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-async-{Guid.NewGuid():N}";
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoAssincronaRepository(gerenciador);
            var outbox = new NpgsqlOutboxStore(gerenciador);

            var hashAsync = ImprimirNotaAsyncUseCase.CalcularHashRequisicao(notaId);
            var solicitacao = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-async-it",
                null,
                null,
                CancellationToken.None);

            Assert.True(solicitacao.EhSucesso);
            Assert.Equal("PROCESSANDO", solicitacao.Valor!.Status);
            Assert.False(solicitacao.Valor.Reexecutado);

            var statusEmAndamento = await repositorio.ObterStatusImpressaoAsync(notaId, CancellationToken.None);
            Assert.True(statusEmAndamento.EhSucesso);
            Assert.Equal("PROCESSANDO", statusEmAndamento.Valor!.StatusImpressao);

            // Enquanto houver reserva PROCESSING, mutações na nota devem ser bloqueadas
            var substituto = ItemNota.Restaurar(
                Guid.NewGuid(),
                notaId,
                Guid.NewGuid(),
                "MUST-NOT-REPLACE",
                "Mutação bloqueada durante processamento assíncrono",
                1,
                DateTimeOffset.UtcNow).Valor!;
            await using (var contexto = CriarContexto(gerenciador))
            {
                var repositorioNota = new EfNotaRepository(contexto);
                var atualizacao = await repositorioNota.SubstituirItensAsync(
                    notaId,
                    [substituto],
                    DateTimeOffset.UtcNow,
                    CancellationToken.None);
                Assert.Equal(ErrosDominio.ImpressaoNotaEmAndamento, atualizacao.Erro);

                var exclusao = await repositorioNota.ExcluirAsync(notaId, CancellationToken.None);
                Assert.Equal(ErrosDominio.ImpressaoNotaEmAndamento, exclusao.Erro);
            }

            var replay = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-async-it",
                null,
                null,
                CancellationToken.None);
            Assert.True(replay.EhSucesso);
            Assert.True(replay.Valor!.Reexecutado);

            var loteSolicitado = await outbox.ReservarLotePendenteAsync(20, CancellationToken.None);
            var msgBaixa = Assert.Single(loteSolicitado, m => m.AgregadoId == notaId && m.ChaveRoteamento == MessagingTopology.RkBaixaSolicitada);
            await outbox.RegistrarFalhaPublicacaoAsync(
                msgBaixa.Id,
                1,
                TimeSpan.Zero,
                "erro_transitorio_teste",
                marcarFalhaDefinitiva: false,
                CancellationToken.None);
            await outbox.MarcarPublicadoAsync(msgBaixa.Id, CancellationToken.None);

            var conflitoHash = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                chave,
                new string('b', 64),
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-async-it",
                null,
                null,
                CancellationToken.None);
            Assert.Equal(ErrosDominio.ConflitoIdempotencia.Codigo, conflitoHash.Erro.Codigo);

            var eventoId = Guid.NewGuid();
            var concluida = await repositorio.ConcluirPorEventoAsync(
                eventoId,
                notaId,
                "corr-async-it",
                null,
                null,
                CancellationToken.None);
            Assert.True(concluida.EhSucesso);
            Assert.True(concluida.Valor);

            var statusConcluido = await repositorio.ObterStatusImpressaoAsync(notaId, CancellationToken.None);
            Assert.True(statusConcluido.EhSucesso);
            Assert.Equal("CONCLUIDA", statusConcluido.Valor!.StatusImpressao);
            Assert.NotNull(statusConcluido.Valor.FechadaEm);

            var replayConcluida = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-async-it",
                null,
                null,
                CancellationToken.None);
            Assert.True(replayConcluida.EhSucesso);
            Assert.True(replayConcluida.Valor!.Reexecutado);
            Assert.Equal("FECHADA", replayConcluida.Valor.Status);

            var duplicada = await repositorio.ConcluirPorEventoAsync(
                eventoId,
                notaId,
                "corr-async-it",
                null,
                null,
                CancellationToken.None);
            Assert.True(duplicada.EhSucesso);
            Assert.False(duplicada.Valor);

            var estado = await LerEstadoAsync(stringConexao, notaId, chave);
            Assert.Equal("FECHADA", estado.StatusNota);
            Assert.Equal("COMPLETED", estado.StatusIdempotencia);

            var loteFechada = await outbox.ReservarLotePendenteAsync(20, CancellationToken.None);
            var msgFechada = Assert.Single(loteFechada, m => m.AgregadoId == notaId && m.ChaveRoteamento == MessagingTopology.RkNotaFechada);
            await outbox.MarcarPublicadoAsync(msgFechada.Id, CancellationToken.None);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task EventoRejeicao_MarcaClaimFailedExpoeErroNoStatusEMantemNotaAberta()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-async-rej-{Guid.NewGuid():N}";
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoAssincronaRepository(gerenciador);

            var hashAsync = ImprimirNotaAsyncUseCase.CalcularHashRequisicao(notaId);
            var solicitacao = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-rej-it",
                null,
                null,
                CancellationToken.None);
            Assert.True(solicitacao.EhSucesso);

            var eventoId = Guid.NewGuid();
            var rejeitada = await repositorio.RegistrarRejeicaoPorEventoAsync(
                eventoId,
                notaId,
                "produto.insufficient_stock",
                "Saldo insuficiente",
                "corr-rej-it",
                CancellationToken.None);
            Assert.True(rejeitada.EhSucesso);
            Assert.True(rejeitada.Valor);

            var duplicada = await repositorio.RegistrarRejeicaoPorEventoAsync(
                eventoId,
                notaId,
                "produto.insufficient_stock",
                "Saldo insuficiente",
                "corr-rej-it",
                CancellationToken.None);
            Assert.True(duplicada.EhSucesso);
            Assert.False(duplicada.Valor);

            var statusFalha = await repositorio.ObterStatusImpressaoAsync(notaId, CancellationToken.None);
            Assert.True(statusFalha.EhSucesso);
            Assert.Equal("FALHA", statusFalha.Valor!.StatusImpressao);
            Assert.Equal("produto.insufficient_stock", statusFalha.Valor.ErroCodigo);
            Assert.Equal("Saldo insuficiente", statusFalha.Valor.ErroMensagem);

            var estado = await LerEstadoAsync(stringConexao, notaId, chave);
            Assert.Equal("ABERTA", estado.StatusNota);
            Assert.Equal("FAILED", estado.StatusIdempotencia);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task ChavesDiferentes_PermitemApenasUmaReservaAssincronaAtivaPorNota()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var primeiraChave = $"integration-first-{Guid.NewGuid():N}";
        var segundaChave = $"integration-second-{Guid.NewGuid():N}";
        var hash = ImprimirNotaAsyncUseCase.CalcularHashRequisicao(notaId);
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoAssincronaRepository(gerenciador);

            var primeiraTarefa = repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                primeiraChave,
                hash,
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-1",
                null,
                null,
                CancellationToken.None);
            var segundaTarefa = repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                segundaChave,
                hash,
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-2",
                null,
                null,
                CancellationToken.None);
            var resultados = await Task.WhenAll(primeiraTarefa, segundaTarefa);

            Assert.Single(resultados, resultado => resultado.EhSucesso);
            var rejeitada = Assert.Single(resultados, resultado => resultado.EhFalha);
            Assert.Equal(ErrosDominio.IdempotenciaEmAndamento, rejeitada.Erro);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task ChaveIdempotenciaExpirada_PodeSerReutilizadaAposVinteEQuatroHoras()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-expired-{Guid.NewGuid():N}";
        await SemearNotaAbertaAsync(stringConexao, notaId);
        await SemearIdempotenciaExpiradaAsync(stringConexao, notaId, chave);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoAssincronaRepository(gerenciador);
            var reservada = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaAsyncUseCase.EscopoIdempotencia,
                chave,
                ImprimirNotaAsyncUseCase.CalcularHashRequisicao(notaId),
                ImprimirNotaAsyncUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-expired",
                null,
                null,
                CancellationToken.None);

            Assert.True(reservada.EhSucesso);
            Assert.False(reservada.Valor!.Reexecutado);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task CatalogoProdutosCqrs_AplicaEventosComInboxVersionamentoESoftDelete()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var produtoId = Guid.NewGuid();
        var msgCriacao = Guid.NewGuid();
        var msgAtualizacao = Guid.NewGuid();
        var msgAntiga = Guid.NewGuid();
        var msgRemocao = Guid.NewGuid();

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            await using var contexto = CriarContexto(gerenciador);
            var catalogo = new EfProdutoCatalogoRepository(contexto, gerenciador);

            var criado = await catalogo.AplicarEventoProdutoAsync(
                msgCriacao, produtoId, "SKU-IT-1", "Produto V1", 1, ativo: true,
                MessagingTopology.RkProdutoCriado, "corr-cat-1", CancellationToken.None);
            Assert.True(criado.EhSucesso && criado.Valor);

            // Replay da mesma mensagem (Inbox deduplica)
            var duplicado = await catalogo.AplicarEventoProdutoAsync(
                msgCriacao, produtoId, "SKU-IT-1", "Produto V1", 1, ativo: true,
                MessagingTopology.RkProdutoCriado, "corr-cat-1", CancellationToken.None);
            Assert.True(duplicado.EhSucesso && !duplicado.Valor);

            // Atualização v2
            var atualizado = await catalogo.AplicarEventoProdutoAsync(
                msgAtualizacao, produtoId, "SKU-IT-2", "Produto V2", 2, ativo: true,
                MessagingTopology.RkProdutoAtualizado, "corr-cat-2", CancellationToken.None);
            Assert.True(atualizado.EhSucesso && atualizado.Valor);

            // Evento fora de ordem (v1) não sobrescreve v2
            var foraDeOrdem = await catalogo.AplicarEventoProdutoAsync(
                msgAntiga, produtoId, "SKU-OLD", "Antigo", 1, ativo: true,
                MessagingTopology.RkProdutoAtualizado, "corr-cat-old", CancellationToken.None);
            Assert.True(foraDeOrdem.EhSucesso);

            var resolvidos = await catalogo.ResolverAtivosAsync([produtoId], CancellationToken.None);
            Assert.True(resolvidos.EhSucesso);
            var snapshot = Assert.Single(resolvidos.Valor!);
            Assert.Equal("SKU-IT-2", snapshot.Codigo);
            Assert.Equal("Produto V2", snapshot.Descricao);

            // Remoção lógica v3 retira produto da resolução ativa
            var removido = await catalogo.AplicarEventoProdutoAsync(
                msgRemocao, produtoId, "SKU-IT-2", "Produto V2", 3, ativo: false,
                MessagingTopology.RkProdutoRemovido, "corr-cat-3", CancellationToken.None);
            Assert.True(removido.EhSucesso && removido.Valor);

            var aposRemocao = await catalogo.ResolverAtivosAsync([produtoId], CancellationToken.None);
            Assert.True(aposRemocao.EhSucesso);
            Assert.Empty(aposRemocao.Valor!);
        }
        finally
        {
            await using var conexao = new NpgsqlConnection(stringConexao);
            await conexao.OpenAsync();
            await using var cmd = new NpgsqlCommand("DELETE FROM produtos_catalogo WHERE id = $1;", conexao);
            AdicionarParametro(cmd, NpgsqlDbType.Uuid, produtoId);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task SemearNotaAbertaAsync(string stringConexao, Guid notaId)
    {
        const string sqlNota = "INSERT INTO notas_fiscais (id, status) VALUES ($1, 'ABERTA');";
        const string sqlItem = """
            INSERT INTO itens_nota_fiscal (
                id, nota_fiscal_id, produto_id, produto_codigo, produto_descricao, quantidade
            ) VALUES ($1, $2, $3, 'INTEGRATION-SKU', 'Produto de integração', 2);
            """;

        await using var conexao = new NpgsqlConnection(stringConexao);
        await conexao.OpenAsync();
        await using var transacao = await conexao.BeginTransactionAsync();
        await using (var nota = new NpgsqlCommand(sqlNota, conexao, transacao))
        {
            AdicionarParametro(nota, NpgsqlDbType.Uuid, notaId);
            await nota.ExecuteNonQueryAsync();
        }

        await using (var item = new NpgsqlCommand(sqlItem, conexao, transacao))
        {
            AdicionarParametro(item, NpgsqlDbType.Uuid, Guid.NewGuid());
            AdicionarParametro(item, NpgsqlDbType.Uuid, notaId);
            AdicionarParametro(item, NpgsqlDbType.Uuid, Guid.NewGuid());
            await item.ExecuteNonQueryAsync();
        }

        await transacao.CommitAsync();
    }

    private static async Task SemearIdempotenciaExpiradaAsync(
        string stringConexao,
        Guid notaId,
        string chave)
    {
        const string sql = """
            INSERT INTO idempotency_keys (
                scope, idempotency_key, request_hash, status, resource_id, created_at, updated_at, expires_at
            ) VALUES (
                $1, $2, repeat('a', 64), 'FAILED', $3,
                clock_timestamp() - INTERVAL '48 hours',
                clock_timestamp() - INTERVAL '25 hours',
                clock_timestamp() - INTERVAL '24 hours'
            );
            """;

        await using var conexao = new NpgsqlConnection(stringConexao);
        await conexao.OpenAsync();
        await using var comando = new NpgsqlCommand(sql, conexao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaAsyncUseCase.EscopoIdempotencia);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chave);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaId);
        await comando.ExecuteNonQueryAsync();
    }

    private static async Task<EstadoPersistido> LerEstadoAsync(
        string stringConexao,
        Guid notaId,
        string chave)
    {
        const string sql = """
            SELECT nf.status,
                   nf.fechada_at,
                   ik.status,
                   ik.response_status,
                   ik.response_body IS NOT NULL
            FROM notas_fiscais AS nf
            JOIN idempotency_keys AS ik
              ON ik.resource_id = nf.id
             AND ik.scope = $2
             AND ik.idempotency_key = $3
            WHERE nf.id = $1;
            """;

        await using var conexao = new NpgsqlConnection(stringConexao);
        await conexao.OpenAsync();
        await using var comando = new NpgsqlCommand(sql, conexao);
        AdicionarParametro(comando, NpgsqlDbType.Uuid, notaId);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaAsyncUseCase.EscopoIdempotencia);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chave);
        await using var leitor = await comando.ExecuteReaderAsync();
        Assert.True(await leitor.ReadAsync());
        return new EstadoPersistido(
            leitor.GetString(0),
            leitor.IsDBNull(1) ? null : leitor.GetFieldValue<DateTimeOffset>(1),
            leitor.GetString(2),
            leitor.IsDBNull(3) ? null : leitor.GetInt16(3),
            leitor.GetBoolean(4));
    }

    private static async Task LimparNotaAsync(string stringConexao, Guid notaId)
    {
        string[] instrucoes =
        [
            "DELETE FROM outbox_messages WHERE aggregate_id = $1;",
            "DELETE FROM idempotency_keys WHERE resource_id = $1;",
            "DELETE FROM itens_nota_fiscal WHERE nota_fiscal_id = $1;",
            "DELETE FROM notas_fiscais WHERE id = $1;",
        ];

        await using var conexao = new NpgsqlConnection(stringConexao);
        await conexao.OpenAsync();
        await using var transacao = await conexao.BeginTransactionAsync();
        foreach (var instrucao in instrucoes)
        {
            await using var comando = new NpgsqlCommand(instrucao, conexao, transacao);
            AdicionarParametro(comando, NpgsqlDbType.Uuid, notaId);
            await comando.ExecuteNonQueryAsync();
        }

        await transacao.CommitAsync();
    }

    private static void AdicionarParametro(NpgsqlCommand comando, NpgsqlDbType tipo, object valor)
    {
        var parametro = comando.CreateParameter();
        parametro.NpgsqlDbType = tipo;
        parametro.Value = valor;
        comando.Parameters.Add(parametro);
    }

    private static FaturamentoDbContext CriarContexto(DatabaseManager gerenciador)
    {
        var opcoes = new DbContextOptionsBuilder<FaturamentoDbContext>()
            .UseNpgsql(gerenciador.FonteDados, npgsql => npgsql.CommandTimeout(5))
            .Options;
        return new FaturamentoDbContext(opcoes);
    }

    private sealed record EstadoPersistido(
        string StatusNota,
        DateTimeOffset? FechadaEm,
        string StatusIdempotencia,
        short? StatusResposta,
        bool PossuiCorpoResposta);
}
