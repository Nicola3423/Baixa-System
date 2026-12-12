using System.Diagnostics;
using Estoque.Domain.Common;
using Estoque.Domain.Entities;
using Estoque.Infrastructure.Messaging;
using Estoque.Infrastructure.Persistence;
using Estoque.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;

namespace Estoque.Infrastructure.IntegrationTests;

public sealed class PostgresIntegrationTests
{
    public const string VariavelStringConexao = "ESTOQUE_TEST_DATABASE_URL";

    private static readonly DateTimeOffset Agora =
        new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(0, 1, 1, "produto.invalid_id")]
    [InlineData(1, 0, 1, "produto.invalid_version")]
    [InlineData(1, 1, 0, "produto.invalid_debit_quantity")]
    public async Task DebitoRejeitaArgumentosInsegurosAntesDeAbrirBanco(
        int seletorId,
        long versao,
        int quantidade,
        string codigoErroEsperado)
    {
        await using var banco = DatabaseManager.Criar(
            "Host=127.0.0.1;Port=1;Database=unreachable;Username=test;Password=test");
        await using var dbContext = CriarDbContext(banco);
        var repositorio = new EfProdutoRepository(dbContext);
        var id = seletorId == 0 ? Guid.Empty : Guid.NewGuid();

        var resultado = await repositorio.AtualizarSaldoAsync(id, versao, quantidade, CancellationToken.None);

        Assert.Equal(codigoErroEsperado, resultado.Erro.Codigo);
    }

    [PostgresFact]
    public async Task CrudRespeitaSoftDeleteEPermiteReusoDeCodigo()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var repositorio = new EfProdutoRepository(dbContext);
        var produto = CriarProduto("SKU-SOFT-DELETE", 10);

        var criado = await repositorio.CriarAsync(produto, CancellationToken.None);
        var buscado = await repositorio.ObterPorIdAsync(produto.Id, CancellationToken.None);
        var listado = await repositorio.ListarAtivosAsync(null, 10, CancellationToken.None);
        var excluido = await repositorio.ExcluirLogicamenteAsync(produto.Id, 1, CancellationToken.None);
        var buscadoAposExclusao = await repositorio.ObterPorIdAsync(produto.Id, CancellationToken.None);
        var reutilizado = await repositorio.CriarAsync(
            CriarProduto("SKU-SOFT-DELETE", 1),
            CancellationToken.None);

        Assert.True(criado.EhSucesso);
        Assert.True(buscado.EhSucesso);
        Assert.Single(listado.Valor!);
        Assert.True(excluido.EhSucesso);
        Assert.Equal(ErrosDominio.ProdutoNaoEncontrado, buscadoAposExclusao.Erro);
        Assert.True(reutilizado.EhSucesso);
    }

    [PostgresFact]
    public async Task ResolucaoEmLote_EhSetBasedOrdenadaEExcluiLinhasRemovidas()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var repositorio = new EfProdutoRepository(dbContext);
        var primeiro = CriarProduto("SKU-RESOLVE-A", 4);
        var segundo = CriarProduto("SKU-RESOLVE-B", 8);
        var excluido = CriarProduto("SKU-RESOLVE-DELETED", 1);
        Assert.True((await repositorio.CriarAsync(primeiro, CancellationToken.None)).EhSucesso);
        Assert.True((await repositorio.CriarAsync(segundo, CancellationToken.None)).EhSucesso);
        Assert.True((await repositorio.CriarAsync(excluido, CancellationToken.None)).EhSucesso);
        Assert.True((await repositorio.ExcluirLogicamenteAsync(
            excluido.Id,
            excluido.Versao,
            CancellationToken.None)).EhSucesso);

        var ordenado = await repositorio.ResolverAtivosPorIdsAsync(
            [segundo.Id, primeiro.Id],
            CancellationToken.None);
        var incompleto = await repositorio.ResolverAtivosPorIdsAsync(
            [primeiro.Id, excluido.Id],
            CancellationToken.None);

        Assert.True(ordenado.EhSucesso);
        Assert.Equal([segundo.Id, primeiro.Id], ordenado.Valor!.Select(produto => produto.Id));
        Assert.Equal(ErrosDominio.ConsultaProdutosIncompleta, incompleto.Erro);
    }

    [PostgresFact]
    public async Task DebitosConcorrentesComMesmaVersaoPermitemApenasUmVencedor()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var contextoPreparacao = CriarDbContext(banco);
        var repositorioPreparacao = new EfProdutoRepository(contextoPreparacao);
        var produto = CriarProduto("SKU-CONCURRENT", 10);
        Assert.True((await repositorioPreparacao.CriarAsync(produto, CancellationToken.None)).EhSucesso);

        await using var primeiroContexto = CriarDbContext(banco);
        await using var segundoContexto = CriarDbContext(banco);
        var primeiroRepositorio = new EfProdutoRepository(primeiroContexto);
        var segundoRepositorio = new EfProdutoRepository(segundoContexto);
        var primeiro = primeiroRepositorio.AtualizarSaldoAsync(produto.Id, 1, 3, CancellationToken.None);
        var segundo = segundoRepositorio.AtualizarSaldoAsync(produto.Id, 1, 3, CancellationToken.None);
        var resultados = await Task.WhenAll(primeiro, segundo);
        await using var contextoLeitura = CriarDbContext(banco);
        var atual = await new EfProdutoRepository(contextoLeitura)
            .ObterPorIdAsync(produto.Id, CancellationToken.None);

        Assert.Single(resultados, resultado => resultado.EhSucesso);
        var falha = Assert.Single(resultados, resultado => resultado.EhFalha);
        Assert.Equal(ErrosDominio.ConflitoVersao, falha.Erro);
        Assert.True(atual.EhSucesso);
        Assert.Equal(7, atual.Valor!.Saldo);
        Assert.Equal(2, atual.Valor.Versao);
    }

    [PostgresFact]
    public async Task DebitoRejeitaSaldoInsuficienteSemAlterarLinha()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var repositorio = new EfProdutoRepository(dbContext);
        var produto = CriarProduto("SKU-INSUFFICIENT", 2);
        Assert.True((await repositorio.CriarAsync(produto, CancellationToken.None)).EhSucesso);

        var debito = await repositorio.AtualizarSaldoAsync(produto.Id, 1, 3, CancellationToken.None);
        var atual = await repositorio.ObterPorIdAsync(produto.Id, CancellationToken.None);

        Assert.Equal(ErrosDominio.SaldoInsuficiente, debito.Erro);
        Assert.Equal(2, atual.Valor!.Saldo);
        Assert.Equal(1, atual.Valor.Versao);
    }

    [PostgresFact]
    public async Task PaginacaoKeysetUsaOrdenacaoPorCodigoSemDuplicatas()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var repositorio = new EfProdutoRepository(dbContext);
        foreach (var codigo in new[] { "C", "A", "B" })
        {
            Assert.True((await repositorio.CriarAsync(
                CriarProduto(codigo, 1),
                CancellationToken.None)).EhSucesso);
        }

        var primeiraPagina = await repositorio.ListarAtivosAsync(null, 2, CancellationToken.None);
        var apos = primeiraPagina.Valor![^1].Codigo;
        var segundaPagina = await repositorio.ListarAtivosAsync(apos, 2, CancellationToken.None);

        Assert.Equal(new[] { "A", "B" }, primeiraPagina.Valor.Select(item => item.Codigo.Valor));
        Assert.Equal(new[] { "C" }, segundaPagina.Valor!.Select(item => item.Codigo.Valor));
    }

    [PostgresFact]
    public async Task PoolPermiteApenasCincoConexoesAbertas()
    {
        await using var banco = CriarBanco();
        var conexoes = new List<NpgsqlConnection>();

        try
        {
            for (var indice = 0; indice < DatabaseManager.TamanhoMaximoPool; indice++)
            {
                conexoes.Add(await banco.AbrirConexaoAsync(CancellationToken.None));
            }

            using var tempoLimite = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
                await banco.AbrirConexaoAsync(tempoLimite.Token));
        }
        finally
        {
            foreach (var conexao in conexoes)
            {
                await conexao.DisposeAsync();
            }
        }
    }

    [PostgresFact]
    public async Task ProjecaoDeListagemAtivaPodeUsarCoveringIndex()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var conexao = await banco.AbrirConexaoAsync(CancellationToken.None);
        await using var transacao = await conexao.BeginTransactionAsync();
        await using (var configuracao = new NpgsqlCommand(
                         "SET LOCAL enable_seqscan = off;",
                         conexao,
                         transacao))
        {
            await configuracao.ExecuteNonQueryAsync();
        }

        const string sql = """
            EXPLAIN (COSTS OFF)
            SELECT id, codigo, descricao, saldo, version, created_at, updated_at,
                   NULL::timestamptz AS deleted_at
            FROM produtos
            WHERE deleted_at IS NULL
            ORDER BY codigo ASC
            LIMIT 20;
            """;
        await using var explicar = new NpgsqlCommand(sql, conexao, transacao);
        await using var leitor = await explicar.ExecuteReaderAsync();
        var plano = new List<string>();
        while (await leitor.ReadAsync())
        {
            plano.Add(leitor.GetString(0));
        }

        Assert.Contains(plano, linha => linha.Contains(
            "Index Only Scan using ux_produtos_codigo_ativos_covering",
            StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task MutacaoBloqueadaRetornaTimeoutDentroDoPrazoDoRepositorio()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var repositorio = new EfProdutoRepository(dbContext);
        var produto = CriarProduto("SKU-LOCKED", 10);
        Assert.True((await repositorio.CriarAsync(produto, CancellationToken.None)).EhSucesso);

        await using var bloqueador = await banco.AbrirConexaoAsync(CancellationToken.None);
        await using var transacao = await bloqueador.BeginTransactionAsync();
        await using (var comandoBloqueio = new NpgsqlCommand(
                         "SELECT id FROM produtos WHERE id = $1 FOR UPDATE;",
                         bloqueador,
                         transacao))
        {
            comandoBloqueio.Parameters.Add(new NpgsqlParameter
            {
                NpgsqlDbType = NpgsqlDbType.Uuid,
                Value = produto.Id,
            });
            await comandoBloqueio.ExecuteScalarAsync();
        }

        var cronometro = Stopwatch.StartNew();
        var resultado = await repositorio.AtualizarSaldoAsync(produto.Id, 1, 1, CancellationToken.None);
        cronometro.Stop();

        Assert.Equal(ErrosDominio.TempoLimiteBanco, resultado.Erro);
        Assert.True(cronometro.Elapsed < TimeSpan.FromSeconds(6));
    }

    [PostgresFact]
    public async Task TimeoutsDeRoleConfiguradosPorMigrationEstaoAtivos()
    {
        await using var banco = CriarBanco();
        await using var conexao = await banco.AbrirConexaoAsync(CancellationToken.None);
        await using var comandoStatement = new NpgsqlCommand("SHOW statement_timeout;", conexao);
        await using var comandoLock = new NpgsqlCommand("SHOW lock_timeout;", conexao);

        var statementTimeout = (string?)await comandoStatement.ExecuteScalarAsync();
        var lockTimeout = (string?)await comandoLock.ExecuteScalarAsync();

        Assert.Equal("10s", statementTimeout);
        Assert.Equal("3s", lockTimeout);
    }

    [PostgresFact]
    public async Task BaixaEmLote_EhAtomicaEReexecutaSemDebitarNovamente()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var produtos = new EfProdutoRepository(dbContext);
        var baixas = new EfEstoqueBaixaRepository(dbContext);
        var primeiro = CriarProduto("SKU-BATCH-FIRST", 10);
        var segundo = CriarProduto("SKU-BATCH-SECOND", 8);
        Assert.True((await produtos.CriarAsync(primeiro, CancellationToken.None)).EhSucesso);
        Assert.True((await produtos.CriarAsync(segundo, CancellationToken.None)).EhSucesso);
        var operacaoId = Guid.NewGuid();
        var itens = new[]
        {
            new BaixaEstoqueItem(primeiro.Id, 3),
            new BaixaEstoqueItem(segundo.Id, 2),
        };

        var aplicada = await baixas.BaixarEmLoteAsync(
            operacaoId,
            $"nf-impressao:{operacaoId:D}",
            new string('a', 64),
            itens,
            CancellationToken.None);
        var reexecutada = await baixas.BaixarEmLoteAsync(
            operacaoId,
            $"nf-impressao:{operacaoId:D}",
            new string('a', 64),
            itens,
            CancellationToken.None);
        var primeiroAtual = await produtos.ObterPorIdAsync(primeiro.Id, CancellationToken.None);
        var segundoAtual = await produtos.ObterPorIdAsync(segundo.Id, CancellationToken.None);

        Assert.True(aplicada.EhSucesso);
        Assert.False(aplicada.Valor!.Reexecutado);
        Assert.True(reexecutada.EhSucesso);
        Assert.True(reexecutada.Valor!.Reexecutado);
        Assert.Equal(7, primeiroAtual.Valor!.Saldo);
        Assert.Equal(6, segundoAtual.Valor!.Saldo);
        Assert.Equal(2, primeiroAtual.Valor.Versao);
        Assert.Equal(2, segundoAtual.Valor.Versao);
    }

    [PostgresFact]
    public async Task BaixaEmLote_SaldoInsuficienteReverteTodosOsProdutosEChaveIdempotencia()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var produtos = new EfProdutoRepository(dbContext);
        var baixas = new EfEstoqueBaixaRepository(dbContext);
        var suficiente = CriarProduto("SKU-BATCH-ENOUGH", 10);
        var insuficiente = CriarProduto("SKU-BATCH-INSUFFICIENT", 1);
        Assert.True((await produtos.CriarAsync(suficiente, CancellationToken.None)).EhSucesso);
        Assert.True((await produtos.CriarAsync(insuficiente, CancellationToken.None)).EhSucesso);
        var operacaoId = Guid.NewGuid();

        var falha = await baixas.BaixarEmLoteAsync(
            operacaoId,
            $"nf-impressao:{operacaoId:D}",
            new string('b', 64),
            [
                new BaixaEstoqueItem(suficiente.Id, 4),
                new BaixaEstoqueItem(insuficiente.Id, 2),
            ],
            CancellationToken.None);
        var atualSuficiente = await produtos.ObterPorIdAsync(suficiente.Id, CancellationToken.None);
        var atualInsuficiente = await produtos.ObterPorIdAsync(insuficiente.Id, CancellationToken.None);

        Assert.Equal(ErrosDominio.SaldoInsuficiente, falha.Erro);
        Assert.Equal(10, atualSuficiente.Valor!.Saldo);
        Assert.Equal(1, atualInsuficiente.Valor!.Saldo);
        Assert.Equal(1, atualSuficiente.Valor.Versao);
        Assert.Equal(1, atualInsuficiente.Valor.Versao);

        await using var conexao = await banco.AbrirConexaoAsync(CancellationToken.None);
        await using var comando = new NpgsqlCommand(
            "SELECT count(*) FROM idempotency_keys WHERE resource_id = $1;",
            conexao);
        comando.Parameters.Add(new NpgsqlParameter
        {
            NpgsqlDbType = NpgsqlDbType.Uuid,
            Value = operacaoId,
        });
        Assert.Equal(0L, (long)(await comando.ExecuteScalarAsync())!);
    }

    [PostgresFact]
    public async Task BaixaEmLote_RejeitaReusoDeChaveOuOperacaoComRequisicaoDiferente()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var dbContext = CriarDbContext(banco);
        var produtos = new EfProdutoRepository(dbContext);
        var baixas = new EfEstoqueBaixaRepository(dbContext);
        var produto = CriarProduto("SKU-BATCH-CONFLICT", 10);
        Assert.True((await produtos.CriarAsync(produto, CancellationToken.None)).EhSucesso);
        var operacaoId = Guid.NewGuid();
        const string chave = "shared-idempotency-key";

        var original = await baixas.BaixarEmLoteAsync(
            operacaoId,
            chave,
            new string('c', 64),
            [new BaixaEstoqueItem(produto.Id, 1)],
            CancellationToken.None);
        var mesmaChavePayloadDiferente = await baixas.BaixarEmLoteAsync(
            operacaoId,
            chave,
            new string('d', 64),
            [new BaixaEstoqueItem(produto.Id, 2)],
            CancellationToken.None);
        var mesmaOperacaoChaveDiferente = await baixas.BaixarEmLoteAsync(
            operacaoId,
            "another-key",
            new string('c', 64),
            [new BaixaEstoqueItem(produto.Id, 1)],
            CancellationToken.None);
        var atual = await produtos.ObterPorIdAsync(produto.Id, CancellationToken.None);

        Assert.True(original.EhSucesso);
        Assert.Equal(ErrosDominio.ConflitoIdempotencia, mesmaChavePayloadDiferente.Erro);
        Assert.Equal(ErrosDominio.ConflitoIdempotencia, mesmaOperacaoChaveDiferente.Erro);
        Assert.Equal(9, atual.Valor!.Saldo);
        Assert.Equal(2, atual.Valor.Versao);
    }

    [PostgresFact]
    public async Task RetentativasConcorrentesEmLoteProduzemUmaBaixaEUmReplay()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);
        await using var contextoProduto = CriarDbContext(banco);
        var produtos = new EfProdutoRepository(contextoProduto);
        var produto = CriarProduto("SKU-BATCH-CONCURRENT", 10);
        Assert.True((await produtos.CriarAsync(produto, CancellationToken.None)).EhSucesso);
        var operacaoId = Guid.NewGuid();
        var chave = $"nf-impressao:{operacaoId:D}";
        var itens = new[] { new BaixaEstoqueItem(produto.Id, 3) };

        await using var primeiroContexto = CriarDbContext(banco);
        await using var segundoContexto = CriarDbContext(banco);
        var primeiraBaixa = new EfEstoqueBaixaRepository(primeiroContexto);
        var segundaBaixa = new EfEstoqueBaixaRepository(segundoContexto);
        var primeira = primeiraBaixa.BaixarEmLoteAsync(
            operacaoId,
            chave,
            new string('e', 64),
            itens,
            CancellationToken.None);
        var segunda = segundaBaixa.BaixarEmLoteAsync(
            operacaoId,
            chave,
            new string('e', 64),
            itens,
            CancellationToken.None);
        var resultados = await Task.WhenAll(primeira, segunda);
        var atual = await produtos.ObterPorIdAsync(produto.Id, CancellationToken.None);

        Assert.All(resultados, resultado => Assert.True(resultado.EhSucesso));
        Assert.Single(resultados, resultado => !resultado.Valor!.Reexecutado);
        Assert.Single(resultados, resultado => resultado.Valor!.Reexecutado);
        Assert.Equal(7, atual.Valor!.Saldo);
        Assert.Equal(2, atual.Valor.Versao);
    }

    [PostgresFact]
    public async Task EventoBaixa_UsaInboxIdempotenteOutboxAtomicoESavepointEmRejeicao()
    {
        await using var banco = CriarBanco();
        await LimparProdutosAsync(banco);

        var produto = CriarProduto("MSG-001", saldo: 5);
        await using (var ctxCriacao = CriarDbContext(banco))
        {
            var repo = new EfProdutoRepository(ctxCriacao);
            var criado = await repo.CriarAsync(produto, CancellationToken.None);
            Assert.True(criado.EhSucesso);
        }

        // 1. Processamento bem-sucedido + deduplicação via Inbox + Outbox confirmado
        var operacaoId = Guid.NewGuid();
        var mensagemId = Guid.NewGuid();
        var evento = new BaixaEstoqueSolicitadaEvento(
            operacaoId,
            $"nf-impressao:{operacaoId:D}",
            [new BaixaEstoqueEventoItem(produto.Id, 3)],
            "corr-pg-ok",
            Agora);

        await using (var ctx = CriarDbContext(banco))
        {
            var handler = new EfEstoqueBaixaEventoHandler(ctx, new ProvedorTempoFixo(Agora));
            var r1 = await handler.ProcessarAsync(mensagemId, evento, "corr-pg-ok", null, null, CancellationToken.None);
            Assert.Equal(StatusProcessamentoBaixa.Processada, r1.Status);
        }

        await using (var ctxDup = CriarDbContext(banco))
        {
            var handler = new EfEstoqueBaixaEventoHandler(ctxDup, new ProvedorTempoFixo(Agora));
            var r2 = await handler.ProcessarAsync(mensagemId, evento, "corr-pg-ok", null, null, CancellationToken.None);
            Assert.Equal(StatusProcessamentoBaixa.Duplicada, r2.Status);
        }

        // 2. Rejeição determinística (saldo insuficiente) grava Inbox + Outbox rejeitado sem debitar
        var operacaoRejeitada = Guid.NewGuid();
        var mensagemRejeitada = Guid.NewGuid();
        var eventoRejeitado = new BaixaEstoqueSolicitadaEvento(
            operacaoRejeitada,
            $"nf-impressao:{operacaoRejeitada:D}",
            [new BaixaEstoqueEventoItem(produto.Id, 99)],
            "corr-pg-rej",
            Agora);

        await using (var ctxRej = CriarDbContext(banco))
        {
            var handler = new EfEstoqueBaixaEventoHandler(ctxRej, new ProvedorTempoFixo(Agora));
            var rRej = await handler.ProcessarAsync(mensagemRejeitada, eventoRejeitado, "corr-pg-rej", null, null, CancellationToken.None);
            Assert.Equal(StatusProcessamentoBaixa.Processada, rRej.Status);
        }

        // 3. Confere saldo final (5 - 3 = 2) e ciclo de vida no NpgsqlOutboxStore
        await using (var ctxCheck = CriarDbContext(banco))
        {
            var repo = new EfProdutoRepository(ctxCheck);
            var atual = await repo.ObterPorIdAsync(produto.Id, CancellationToken.None);
            Assert.True(atual.EhSucesso);
            Assert.Equal(2, atual.Valor!.Saldo);
        }

        var outbox = new NpgsqlOutboxStore(banco);
        Assert.True(await outbox.ContarPendentesAsync(CancellationToken.None) >= 3);
        var lote = await outbox.ReservarLotePendenteAsync(10, CancellationToken.None);
        Assert.Contains(lote, item => item.ChaveRoteamento == MessagingTopology.RkProdutoCriado);
        Assert.Contains(lote, item => item.ChaveRoteamento == MessagingTopology.RkBaixaConfirmada);
        Assert.Contains(lote, item => item.ChaveRoteamento == MessagingTopology.RkBaixaRejeitada);

        var primeiro = lote[0];
        await outbox.RegistrarFalhaPublicacaoAsync(
            primeiro.Id,
            1,
            TimeSpan.Zero,
            "erro_transitorio_teste",
            marcarFalhaDefinitiva: false,
            CancellationToken.None);

        foreach (var item in lote)
        {
            await outbox.MarcarPublicadoAsync(item.Id, CancellationToken.None);
        }

        Assert.Equal(0, await outbox.ContarPendentesAsync(CancellationToken.None));
    }

    private static DatabaseManager CriarBanco()
    {
        var stringConexao = Environment.GetEnvironmentVariable(VariavelStringConexao)!;
        var configuracao = new NpgsqlConnectionStringBuilder(stringConexao);
        if (string.IsNullOrWhiteSpace(configuracao.Database) ||
            !configuracao.Database.Contains("test", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{VariavelStringConexao} deve apontar para um banco dedicado cujo nome contenha 'test'.");
        }

        return DatabaseManager.Criar(configuracao.ConnectionString);
    }

    private static EstoqueDbContext CriarDbContext(DatabaseManager banco)
    {
        var opcoes = new DbContextOptionsBuilder<EstoqueDbContext>()
            .UseNpgsql(
                banco.FonteDados,
                postgres => postgres.CommandTimeout(5))
            .Options;
        return new EstoqueDbContext(opcoes);
    }

    private static async Task LimparProdutosAsync(DatabaseManager banco)
    {
        await using var conexao = await banco.AbrirConexaoAsync(CancellationToken.None);
        await using var comando = new NpgsqlCommand(
            "TRUNCATE TABLE inbox_messages, outbox_messages, idempotency_keys, produtos;",
            conexao)
        {
            CommandTimeout = 5,
        };
        await comando.ExecuteNonQueryAsync();
    }

    private static Produto CriarProduto(string codigo, int saldo) =>
        Produto.Criar(codigo, $"Produto {codigo}", saldo, new ProvedorTempoFixo(Agora)).Valor!;

    private sealed class ProvedorTempoFixo(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }
}
