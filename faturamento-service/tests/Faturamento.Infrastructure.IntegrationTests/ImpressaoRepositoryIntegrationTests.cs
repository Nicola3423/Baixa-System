using System.Security.Cryptography;
using System.Text;
using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;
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
    public async Task ReservaConcluida_EhReexecutadaSemCriarNovaReserva()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-replay-{Guid.NewGuid():N}";
        var hash = CalcularHashRequisicao(notaId);
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoRepository(gerenciador);

            var reservada = await repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                CancellationToken.None);
            var concluida = await repositorio.ConcluirAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                CancellationToken.None);
            var reexecutada = await repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                CancellationToken.None);

            Assert.True(reservada.EhSucesso);
            Assert.False(reservada.Valor!.Reexecutado);
            Assert.True(concluida.EhSucesso);
            Assert.Equal(StatusNF.Fechada, concluida.Valor!.Status);
            Assert.True(reexecutada.EhSucesso);
            Assert.True(reexecutada.Valor!.Reexecutado);
            Assert.Equal(StatusNF.Fechada, reexecutada.Valor.NotaFiscal.Status);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task RejeicaoConfirmadaEstoque_LiberaReservaEMantemNotaAberta()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-failure-{Guid.NewGuid():N}";
        var hash = CalcularHashRequisicao(notaId);
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoRepository(gerenciador);

            var reservada = await repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                CancellationToken.None);
            var falhou = await repositorio.RegistrarFalhaAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                ErrosDominio.SaldoInsuficiente,
                CancellationToken.None);
            var estado = await LerEstadoAsync(stringConexao, notaId, chave);

            Assert.True(reservada.EhSucesso);
            Assert.True(falhou.EhSucesso);
            Assert.Equal("ABERTA", estado.StatusNota);
            Assert.Null(estado.FechadaEm);
            Assert.Equal("FAILED", estado.StatusIdempotencia);
            Assert.Equal((short)422, estado.StatusResposta);

            var reservadaNovamente = await repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                CancellationToken.None);
            Assert.True(reservadaNovamente.EhSucesso);
            Assert.False(reservadaNovamente.Valor!.Reexecutado);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task CommitRemotoComRespostaPerdida_BloqueiaMutacoesAteReplayFecharNota()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-ambiguous-{Guid.NewGuid():N}";
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorioImpressao = new NpgsqlImpressaoRepository(gerenciador);
            var estoque = new EstoqueClientCommitERespostaPerdida();
            var casoUso = new ImprimirNotaUseCase(repositorioImpressao, estoque);

            var primeiraTentativa = await casoUso.ExecutarAsync(
                notaId,
                chave,
                "integration-ambiguous-first",
                "Bearer integration-token",
                CancellationToken.None);
            var estadoAmbiguo = await LerEstadoAsync(stringConexao, notaId, chave);

            Assert.True(primeiraTentativa.EhFalha);
            Assert.Equal(ErrosDominio.TempoLimiteEstoque, primeiraTentativa.Erro);
            Assert.Equal(1, estoque.ContagemCommitsBaixa);
            Assert.Equal("ABERTA", estadoAmbiguo.StatusNota);
            Assert.Equal("PROCESSING", estadoAmbiguo.StatusIdempotencia);
            Assert.False(estadoAmbiguo.LeaseAtivo);

            var substituto = ItemNota.Restaurar(
                Guid.NewGuid(),
                notaId,
                Guid.NewGuid(),
                "MUST-NOT-REPLACE",
                "Mutação bloqueada durante reconciliação",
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

                Assert.True(atualizacao.EhFalha);
                Assert.Equal(ErrosDominio.ImpressaoNotaEmAndamento, atualizacao.Erro);
            }

            await using (var contexto = CriarContexto(gerenciador))
            {
                var repositorioNota = new EfNotaRepository(contexto);
                var exclusao = await repositorioNota.ExcluirAsync(
                    notaId,
                    CancellationToken.None);

                Assert.True(exclusao.EhFalha);
                Assert.Equal(ErrosDominio.ImpressaoNotaEmAndamento, exclusao.Erro);
            }

            var replay = await casoUso.ExecutarAsync(
                notaId,
                chave,
                "integration-ambiguous-replay",
                "Bearer integration-token",
                CancellationToken.None);
            var estadoReconciliado = await LerEstadoAsync(stringConexao, notaId, chave);

            Assert.True(replay.EhSucesso);
            Assert.Equal(StatusNF.Fechada, replay.Valor!.Status);
            Assert.Equal(1, estoque.ContagemCommitsBaixa);
            Assert.Equal(1, estoque.ContagemReplays);
            Assert.Equal("FECHADA", estadoReconciliado.StatusNota);
            Assert.Equal("COMPLETED", estadoReconciliado.StatusIdempotencia);
            Assert.False(estadoReconciliado.LeaseAtivo);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task ChavesDiferentes_PermitemApenasUmaReservaAtivaPorNota()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var primeiraChave = $"integration-first-{Guid.NewGuid():N}";
        var segundaChave = $"integration-second-{Guid.NewGuid():N}";
        var hash = CalcularHashRequisicao(notaId);
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoRepository(gerenciador);

            var primeiraTarefa = repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                primeiraChave,
                hash,
                CancellationToken.None);
            var segundaTarefa = repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                segundaChave,
                hash,
                CancellationToken.None);
            var resultados = await Task.WhenAll(primeiraTarefa, segundaTarefa);

            Assert.Single(resultados, resultado => resultado.EhSucesso);
            var rejeitada = Assert.Single(resultados, resultado => resultado.EhFalha);
            Assert.Equal(ErrosDominio.IdempotenciaEmAndamento, rejeitada.Erro);

            var chaveVencedora = resultados[0].EhSucesso ? primeiraChave : segundaChave;
            var liberada = await repositorio.LiberarReservaParaRetentativaAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chaveVencedora,
                hash,
                CancellationToken.None);
            Assert.True(liberada.EhSucesso);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    [PostgresFact]
    public async Task Concluir_FechaNotaAtomicamentoEArmazenaResposta()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-complete-{Guid.NewGuid():N}";
        var hash = CalcularHashRequisicao(notaId);
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoRepository(gerenciador);
            var reservada = await repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                CancellationToken.None);

            var concluida = await repositorio.ConcluirAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hash,
                CancellationToken.None);
            var estado = await LerEstadoAsync(stringConexao, notaId, chave);

            Assert.True(reservada.EhSucesso);
            Assert.True(concluida.EhSucesso);
            Assert.Equal("FECHADA", estado.StatusNota);
            Assert.NotNull(estado.FechadaEm);
            Assert.Equal("COMPLETED", estado.StatusIdempotencia);
            Assert.Equal((short)200, estado.StatusResposta);
            Assert.True(estado.PossuiCorpoResposta);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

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
            var repositorio = new NpgsqlImpressaoRepository(gerenciador);
            var reservada = await repositorio.TentarReservarAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                CalcularHashRequisicao(notaId),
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
    public async Task FluxoAssincrono_SolicitaGravaOutboxConcluiPorEventoEDeduplicaInbox()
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

            var hashAsync = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes($"POST\n/notas/{notaId:D}/imprimir-async")))
                .ToLowerInvariant();
            var solicitacao = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-async-it",
                null,
                null,
                CancellationToken.None);

            Assert.True(solicitacao.EhSucesso);
            Assert.Equal("PROCESSANDO", solicitacao.Valor!.Status);
            Assert.False(solicitacao.Valor.Reexecutado);

            var replay = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(notaId),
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
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                new string('b', 64),
                ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-async-it",
                null,
                null,
                CancellationToken.None);
            Assert.Equal(ErrosDominio.ConflitoIdempotencia.Codigo, conflitoHash.Erro.Codigo);

            var reconciliacao = await repositorio.EnfileirarReconciliacaoAsync(
                notaId,
                ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(notaId),
                "corr-async-reconcile",
                null,
                null,
                CancellationToken.None);
            Assert.True(reconciliacao.EhSucesso);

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

            var replayConcluida = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(notaId),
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
    public async Task EventoRejeicao_MarcaClaimFailedEMantemNotaAberta()
    {
        var stringConexao = PostgresFactAttribute.ObterStringConexao();
        var notaId = Guid.NewGuid();
        var chave = $"integration-async-rej-{Guid.NewGuid():N}";
        await SemearNotaAbertaAsync(stringConexao, notaId);

        try
        {
            await using var gerenciador = DatabaseManager.Criar(stringConexao);
            var repositorio = new NpgsqlImpressaoAssincronaRepository(gerenciador);

            var hashAsync = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes($"POST\n/notas/{notaId:D}/imprimir-async")))
                .ToLowerInvariant();
            var solicitacao = await repositorio.SolicitarImpressaoAssincronaAsync(
                notaId,
                ImprimirNotaUseCase.EscopoIdempotencia,
                chave,
                hashAsync,
                ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(notaId),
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

            var estado = await LerEstadoAsync(stringConexao, notaId, chave);
            Assert.Equal("ABERTA", estado.StatusNota);
            Assert.Equal("FAILED", estado.StatusIdempotencia);
        }
        finally
        {
            await LimparNotaAsync(stringConexao, notaId);
        }
    }

    private static async Task SemearNotaAbertaAsync(string stringConexao, Guid notaId)
    {
        const string sqlNota = """
            INSERT INTO notas_fiscais (id, status)
            VALUES ($1, 'ABERTA');
            """;
        const string sqlItem = """
            INSERT INTO itens_nota_fiscal (
                id,
                nota_fiscal_id,
                produto_id,
                produto_codigo,
                produto_descricao,
                quantidade
            )
            VALUES ($1, $2, $3, 'INTEGRATION-SKU', 'Produto de integração', 2);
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
                scope,
                idempotency_key,
                request_hash,
                status,
                resource_id,
                created_at,
                updated_at,
                expires_at
            ) VALUES (
                $1,
                $2,
                repeat('a', 64),
                'FAILED',
                $3,
                clock_timestamp() - INTERVAL '48 hours',
                clock_timestamp() - INTERVAL '25 hours',
                clock_timestamp() - INTERVAL '24 hours'
            );
            """;

        await using var conexao = new NpgsqlConnection(stringConexao);
        await conexao.OpenAsync();
        await using var comando = new NpgsqlCommand(sql, conexao);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaUseCase.EscopoIdempotencia);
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
                   ik.response_body IS NOT NULL,
                   ik.status = 'PROCESSING'
                   AND COALESCE(
                           ik.locked_until,
                           ik.updated_at + INTERVAL '30 seconds'
                       ) > clock_timestamp()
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
        AdicionarParametro(comando, NpgsqlDbType.Varchar, ImprimirNotaUseCase.EscopoIdempotencia);
        AdicionarParametro(comando, NpgsqlDbType.Varchar, chave);
        await using var leitor = await comando.ExecuteReaderAsync();
        Assert.True(await leitor.ReadAsync());
        return new EstadoPersistido(
            leitor.GetString(0),
            leitor.IsDBNull(1) ? null : leitor.GetFieldValue<DateTimeOffset>(1),
            leitor.GetString(2),
            leitor.IsDBNull(3) ? null : leitor.GetInt16(3),
            leitor.GetBoolean(4),
            leitor.GetBoolean(5));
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

    private static string CalcularHashRequisicao(Guid notaId)
    {
        var canonica = $"POST\n/notas/{notaId:D}/imprimir";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonica)))
            .ToLowerInvariant();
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
        bool PossuiCorpoResposta,
        bool LeaseAtivo);

    private sealed class EstoqueClientCommitERespostaPerdida : IEstoqueClient
    {
        private BaixaEstoqueRequest? _requisicaoConfirmada;

        public int ContagemCommitsBaixa { get; private set; }

        public int ContagemReplays { get; private set; }

        public Task<Resultado<IReadOnlyList<ProdutoSnapshot>>> ResolverProdutosAsync(
            IReadOnlyCollection<Guid> produtoIds,
            string correlationId,
            string? autorizacao,
            CancellationToken cancellationToken) =>
            Task.FromResult(Resultado<IReadOnlyList<ProdutoSnapshot>>.Sucesso([]));

        public Task<Resultado> BaixarAsync(
            BaixaEstoqueRequest requisicao,
            string correlationId,
            string? autorizacao,
            CancellationToken cancellationToken)
        {
            if (_requisicaoConfirmada is null)
            {
                _requisicaoConfirmada = requisicao;
                ContagemCommitsBaixa++;
                return Task.FromResult(Resultado.Falha(ErrosDominio.TempoLimiteEstoque));
            }

            var mesmaOperacao =
                requisicao.NotaFiscalId == _requisicaoConfirmada.NotaFiscalId &&
                requisicao.ChaveIdempotencia == _requisicaoConfirmada.ChaveIdempotencia &&
                requisicao.Itens.SequenceEqual(_requisicaoConfirmada.Itens);
            if (!mesmaOperacao)
            {
                return Task.FromResult(Resultado.Falha(ErrosDominio.EstoqueIndisponivel));
            }

            ContagemReplays++;
            return Task.FromResult(Resultado.Sucesso());
        }
    }
}
