using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Application.UseCases;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Application.Tests;

public sealed class ImprimirNotaUseCaseTests
{
    private static readonly DateTimeOffset Agora =
        new(2026, 8, 14, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Executar_RejeitaChaveAusenteAntesDaReserva()
    {
        var repositorio = new RepositorioImpressaoFake();
        var estoque = new EstoqueClientFake();
        var casoUso = new ImprimirNotaUseCase(repositorio, estoque);

        var resultado = await casoUso.ExecutarAsync(
            Guid.NewGuid(),
            " ",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.ChaveIdempotenciaObrigatoria, resultado.Erro);
        Assert.Equal(0, repositorio.ChamadasReservar);
        Assert.Equal(0, estoque.Chamadas);
    }

    [Fact]
    public async Task Executar_ReexecutaReservaConcluidaSemChamarEstoque()
    {
        var fechada = CriarNota(StatusNF.Fechada);
        var repositorio = new RepositorioImpressaoFake
        {
            ResultadoReserva = Resultado<ImpressaoReserva>.Sucesso(
                new ImpressaoReserva(fechada, Reexecutado: true)),
        };
        var estoque = new EstoqueClientFake();
        var casoUso = new ImprimirNotaUseCase(repositorio, estoque);

        var resultado = await casoUso.ExecutarAsync(
            fechada.Id,
            "key-1",
            "corr-1",
            "Bearer token",
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.True(resultado.Valor!.Reexecutado);
        Assert.Equal(StatusNF.Fechada, resultado.Valor.Status);
        Assert.Equal(0, estoque.Chamadas);
        Assert.Equal(0, repositorio.ChamadasConcluir);
    }

    [Fact]
    public async Task Executar_AgregaProdutosEPropagaContextoDaChamada()
    {
        var produtoId = Guid.NewGuid();
        var aberta = CriarNota(StatusNF.Aberta, produtoId, 2, 3);
        var fechada = Fechar(aberta);
        var repositorio = new RepositorioImpressaoFake
        {
            ResultadoReserva = Resultado<ImpressaoReserva>.Sucesso(
                new ImpressaoReserva(aberta, Reexecutado: false)),
            ResultadoConclusao = Resultado<NotaFiscal>.Sucesso(fechada),
        };
        var estoque = new EstoqueClientFake();
        var casoUso = new ImprimirNotaUseCase(repositorio, estoque);

        var resultado = await casoUso.ExecutarAsync(
            aberta.Id,
            " key-1 ",
            "corr-123",
            "Bearer service-token",
            CancellationToken.None);

        Assert.True(resultado.EhSucesso);
        Assert.False(resultado.Valor!.Reexecutado);
        Assert.Equal(StatusNF.Fechada, resultado.Valor.Status);
        Assert.Equal(1, estoque.Chamadas);
        Assert.Equal("corr-123", estoque.UltimoCorrelationId);
        Assert.Equal("Bearer service-token", estoque.UltimaAutorizacao);
        Assert.Equal(
            ImprimirNotaUseCase.CriarChaveIdempotenciaDownstream(aberta.Id),
            estoque.UltimaRequisicao!.ChaveIdempotencia);
        var item = Assert.Single(estoque.UltimaRequisicao.Itens);
        Assert.Equal(produtoId, item.ProdutoId);
        Assert.Equal(5, item.Quantidade);
        Assert.Equal("key-1", repositorio.UltimaChave);
        Assert.Equal(64, repositorio.UltimoHash!.Length);
        Assert.Equal(1, repositorio.ChamadasConcluir);
        Assert.Equal(0, repositorio.ChamadasFalha);
    }

    public static TheoryData<Erro> ErrosAmbiguosEstoque => new()
    {
        ErrosDominio.TempoLimiteEstoque,
        ErrosDominio.EstoqueIndisponivel,
        ErrosDominio.RequisicaoCancelada,
    };

    public static TheoryData<Erro> ErrosConfirmadosEstoque => new()
    {
        ErrosDominio.SaldoInsuficiente,
        ErrosDominio.QuantidadeItemInvalida,
    };

    [Theory]
    [MemberData(nameof(ErrosAmbiguosEstoque))]
    public async Task Executar_LiberaReservaParaRetentativaQuandoResultadoDoEstoqueEhAmbiguo(Erro erroEstoque)
    {
        var aberta = CriarNota(StatusNF.Aberta);
        var repositorio = new RepositorioImpressaoFake
        {
            ResultadoReserva = Resultado<ImpressaoReserva>.Sucesso(
                new ImpressaoReserva(aberta, Reexecutado: false)),
        };
        var estoque = new EstoqueClientFake
        {
            ResultadoBaixa = Resultado.Falha(erroEstoque),
        };
        var casoUso = new ImprimirNotaUseCase(repositorio, estoque);

        var resultado = await casoUso.ExecutarAsync(
            aberta.Id,
            "key-1",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Equal(erroEstoque, resultado.Erro);
        Assert.Equal(1, repositorio.ChamadasLiberarRetentativa);
        Assert.Equal(0, repositorio.ChamadasFalha);
        Assert.Equal(0, repositorio.ChamadasConcluir);
    }

    [Theory]
    [MemberData(nameof(ErrosConfirmadosEstoque))]
    public async Task Executar_MarcaReservaComoFalhaQuandoRejeicaoDoEstoqueEhConfirmada(Erro erroEstoque)
    {
        var aberta = CriarNota(StatusNF.Aberta);
        var repositorio = new RepositorioImpressaoFake
        {
            ResultadoReserva = Resultado<ImpressaoReserva>.Sucesso(
                new ImpressaoReserva(aberta, Reexecutado: false)),
        };
        var estoque = new EstoqueClientFake
        {
            ResultadoBaixa = Resultado.Falha(erroEstoque),
        };
        var casoUso = new ImprimirNotaUseCase(repositorio, estoque);

        var resultado = await casoUso.ExecutarAsync(
            aberta.Id,
            "key-1",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Equal(erroEstoque, resultado.Erro);
        Assert.Equal(1, repositorio.ChamadasFalha);
        Assert.Equal(erroEstoque, repositorio.UltimoMotivoFalha);
        Assert.Equal(0, repositorio.ChamadasLiberarRetentativa);
        Assert.Equal(0, repositorio.ChamadasConcluir);
    }

    [Fact]
    public async Task Executar_NaoChamaDependenciaQuandoReservaFalha()
    {
        var repositorio = new RepositorioImpressaoFake
        {
            ResultadoReserva = Resultado<ImpressaoReserva>.Falha(ErrosDominio.IdempotenciaEmAndamento),
        };
        var estoque = new EstoqueClientFake();
        var casoUso = new ImprimirNotaUseCase(repositorio, estoque);

        var resultado = await casoUso.ExecutarAsync(
            Guid.NewGuid(),
            "key-1",
            "corr-1",
            null,
            CancellationToken.None);

        Assert.True(resultado.EhFalha);
        Assert.Equal(ErrosDominio.IdempotenciaEmAndamento, resultado.Erro);
        Assert.Equal(0, estoque.Chamadas);
    }

    private static NotaFiscal CriarNota(
        StatusNF status,
        Guid? produtoId = null,
        params int[] quantidades)
    {
        var notaId = Guid.NewGuid();
        var valores = quantidades.Length == 0 ? [2] : quantidades;
        var itens = valores.Select(quantidade => ItemNota.Restaurar(
            Guid.NewGuid(),
            notaId,
            produtoId ?? Guid.NewGuid(),
            "SKU",
            "Produto",
            quantidade,
            Agora).Valor!).ToArray();
        return NotaFiscal.Restaurar(
            notaId,
            10,
            status,
            itens,
            Agora,
            Agora,
            status == StatusNF.Fechada ? Agora : null).Valor!;
    }

    private static NotaFiscal Fechar(NotaFiscal nota) =>
        nota.Fechar(Agora.AddSeconds(1)).Valor!;

    private sealed class EstoqueClientFake : IEstoqueClient
    {
        public int Chamadas { get; private set; }
        public BaixaEstoqueRequest? UltimaRequisicao { get; private set; }
        public string? UltimoCorrelationId { get; private set; }
        public string? UltimaAutorizacao { get; private set; }
        public Resultado ResultadoBaixa { get; init; } = Resultado.Sucesso();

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
            Chamadas++;
            UltimaRequisicao = requisicao;
            UltimoCorrelationId = correlationId;
            UltimaAutorizacao = autorizacao;
            return Task.FromResult(ResultadoBaixa);
        }
    }

    private sealed class RepositorioImpressaoFake : IImpressaoRepository
    {
        public int ChamadasReservar { get; private set; }
        public int ChamadasConcluir { get; private set; }
        public int ChamadasFalha { get; private set; }
        public int ChamadasLiberarRetentativa { get; private set; }
        public string? UltimaChave { get; private set; }
        public string? UltimoHash { get; private set; }
        public Erro? UltimoMotivoFalha { get; private set; }
        public Resultado<ImpressaoReserva> ResultadoReserva { get; init; } =
            Resultado<ImpressaoReserva>.Falha(ErrosDominio.NotaNaoEncontrada);
        public Resultado<NotaFiscal> ResultadoConclusao { get; init; } =
            Resultado<NotaFiscal>.Falha(ErrosDominio.NotaNaoEncontrada);

        public Task<Resultado<ImpressaoReserva>> TentarReservarAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            CancellationToken cancellationToken)
        {
            ChamadasReservar++;
            UltimaChave = chaveIdempotencia;
            UltimoHash = hashRequisicao;
            return Task.FromResult(ResultadoReserva);
        }

        public Task<Resultado<NotaFiscal>> ConcluirAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            CancellationToken cancellationToken)
        {
            ChamadasConcluir++;
            return Task.FromResult(ResultadoConclusao);
        }

        public Task<Resultado> RegistrarFalhaAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            Erro motivo,
            CancellationToken cancellationToken)
        {
            ChamadasFalha++;
            UltimoMotivoFalha = motivo;
            return Task.FromResult(Resultado.Sucesso());
        }

        public Task<Resultado> LiberarReservaParaRetentativaAsync(
            Guid notaFiscalId,
            string escopo,
            string chaveIdempotencia,
            string hashRequisicao,
            CancellationToken cancellationToken)
        {
            ChamadasLiberarRetentativa++;
            return Task.FromResult(Resultado.Sucesso());
        }
    }
}
