using Faturamento.Application.DTOs;
using Faturamento.Application.Interfaces;
using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;
using Faturamento.Domain.Enums;

namespace Faturamento.Application.UseCases;

public sealed class NotaUseCases
{
    public const int TamanhoPadraoPagina = 50;
    public const int TamanhoMaximoPagina = 100;
    public const int MaximoItens = 100;

    private readonly INotaRepository _repositorio;
    private readonly IEstoqueClient _estoqueClient;
    private readonly TimeProvider _provedorTempo;

    public NotaUseCases(
        INotaRepository repositorio,
        IEstoqueClient estoqueClient,
        TimeProvider provedorTempo)
    {
        _repositorio = repositorio;
        _estoqueClient = estoqueClient;
        _provedorTempo = provedorTempo;
    }

    public async Task<Resultado<NotaFiscalDto>> CriarAsync(
        CriarNotaCommand comando,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        var notaId = Guid.NewGuid();
        var agora = _provedorTempo.GetUtcNow();
        var itens = await ResolverEMontarItensAsync(
            notaId,
            comando.Itens,
            agora,
            correlationId,
            autorizacao,
            cancellationToken).ConfigureAwait(false);
        if (itens.EhFalha)
        {
            return Resultado<NotaFiscalDto>.Falha(itens.Erro);
        }

        var criada = await _repositorio.CriarAsync(
            notaId,
            itens.Valor!,
            agora,
            cancellationToken).ConfigureAwait(false);
        return criada.EhSucesso
            ? Resultado<NotaFiscalDto>.Sucesso(ParaDto(criada.Valor!))
            : Resultado<NotaFiscalDto>.Falha(criada.Erro);
    }

    public async Task<Resultado<NotaFiscalDto>> ObterPorIdAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
        {
            return Resultado<NotaFiscalDto>.Falha(ErrosDominio.IdNotaInvalido);
        }

        var resultado = await _repositorio.ObterPorIdAsync(id, cancellationToken)
            .ConfigureAwait(false);
        return resultado.EhSucesso
            ? Resultado<NotaFiscalDto>.Sucesso(ParaDto(resultado.Valor!))
            : Resultado<NotaFiscalDto>.Falha(resultado.Erro);
    }

    public async Task<Resultado<NotaPageDto>> ListarAsync(
        ListarNotasQuery consulta,
        CancellationToken cancellationToken)
    {
        if (consulta.Limite is < 1 or > TamanhoMaximoPagina)
        {
            return Resultado<NotaPageDto>.Falha(ErrosDominio.CursorInvalido);
        }

        var decodificado = NotaCursorCodec.Decodificar(consulta.Cursor);
        if (decodificado.EhFalha)
        {
            return Resultado<NotaPageDto>.Falha(decodificado.Erro);
        }

        var resultado = await _repositorio.ListarAsync(
            decodificado.Valor,
            consulta.Limite + 1,
            cancellationToken).ConfigureAwait(false);
        if (resultado.EhFalha)
        {
            return Resultado<NotaPageDto>.Falha(resultado.Erro);
        }

        var temMais = resultado.Valor!.Count > consulta.Limite;
        var itensPagina = resultado.Valor.Take(consulta.Limite).ToArray();
        var proximoCursor = temMais && itensPagina.Length > 0
            ? NotaCursorCodec.Codificar(itensPagina[^1].Numero)
            : null;
        return Resultado<NotaPageDto>.Sucesso(new NotaPageDto(
            itensPagina.Select(ParaDto).ToArray(),
            proximoCursor,
            temMais));
    }

    public async Task<Resultado<NotaFiscalDto>> AtualizarAsync(
        AtualizarNotaCommand comando,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        if (comando.Id == Guid.Empty)
        {
            return Resultado<NotaFiscalDto>.Falha(ErrosDominio.IdNotaInvalido);
        }

        var agora = _provedorTempo.GetUtcNow();
        var itens = await ResolverEMontarItensAsync(
            comando.Id,
            comando.Itens,
            agora,
            correlationId,
            autorizacao,
            cancellationToken).ConfigureAwait(false);
        if (itens.EhFalha)
        {
            return Resultado<NotaFiscalDto>.Falha(itens.Erro);
        }

        var atualizada = await _repositorio.SubstituirItensAsync(
            comando.Id,
            itens.Valor!,
            agora,
            cancellationToken).ConfigureAwait(false);
        return atualizada.EhSucesso
            ? Resultado<NotaFiscalDto>.Sucesso(ParaDto(atualizada.Valor!))
            : Resultado<NotaFiscalDto>.Falha(atualizada.Erro);
    }

    public Task<Resultado> ExcluirAsync(Guid id, CancellationToken cancellationToken) =>
        id == Guid.Empty
            ? Task.FromResult(Resultado.Falha(ErrosDominio.IdNotaInvalido))
            : _repositorio.ExcluirAsync(id, cancellationToken);

    private async Task<Resultado<IReadOnlyList<ItemNota>>> ResolverEMontarItensAsync(
        Guid notaId,
        IReadOnlyList<NotaItemCommand>? comandos,
        DateTimeOffset agora,
        string correlationId,
        string? autorizacao,
        CancellationToken cancellationToken)
    {
        if (comandos is null || comandos.Count == 0)
        {
            return Resultado<IReadOnlyList<ItemNota>>.Falha(ErrosDominio.NotaSemItens);
        }

        if (comandos.Count > MaximoItens)
        {
            return Resultado<IReadOnlyList<ItemNota>>.Falha(ErrosDominio.LimiteItensNotaExcedido);
        }

        if (comandos.Select(item => item.ProdutoId).Distinct().Count() != comandos.Count)
        {
            return Resultado<IReadOnlyList<ItemNota>>.Falha(ErrosDominio.ProdutoDuplicadoNaNota);
        }

        if (comandos.Any(comando => comando.ProdutoId == Guid.Empty))
        {
            return Resultado<IReadOnlyList<ItemNota>>.Falha(ErrosDominio.IdProdutoItemInvalido);
        }

        if (comandos.Any(comando => comando.Quantidade <= 0))
        {
            return Resultado<IReadOnlyList<ItemNota>>.Falha(ErrosDominio.QuantidadeItemInvalida);
        }

        // O serviço de estoque é dono dos metadados de produto. Código e descrição
        // enviados pelo cliente são ignorados propositalmente e nunca chegam à persistência.
        // Esta chamada de rede termina antes de o repositório abrir sua transação curta no banco.
        var resolvidos = await _estoqueClient.ResolverProdutosAsync(
            comandos.Select(comando => comando.ProdutoId).ToArray(),
            correlationId,
            autorizacao,
            cancellationToken).ConfigureAwait(false);
        if (resolvidos.EhFalha)
        {
            return Resultado<IReadOnlyList<ItemNota>>.Falha(resolvidos.Erro);
        }

        var snapshots = resolvidos.Valor!
            .GroupBy(snapshot => snapshot.Id)
            .ToDictionary(grupo => grupo.Key, grupo => grupo.First());
        if (snapshots.Count != comandos.Count)
        {
            return Resultado<IReadOnlyList<ItemNota>>.Falha(ErrosDominio.ProdutoEstoqueNaoEncontrado);
        }

        var itens = new List<ItemNota>(comandos.Count);
        foreach (var comando in comandos)
        {
            if (!snapshots.TryGetValue(comando.ProdutoId, out var snapshot))
            {
                return Resultado<IReadOnlyList<ItemNota>>.Falha(ErrosDominio.ProdutoEstoqueNaoEncontrado);
            }

            var item = ItemNota.Restaurar(
                Guid.NewGuid(),
                notaId,
                comando.ProdutoId,
                snapshot.Codigo,
                snapshot.Descricao,
                comando.Quantidade,
                agora);
            if (item.EhFalha)
            {
                return Resultado<IReadOnlyList<ItemNota>>.Falha(item.Erro);
            }

            itens.Add(item.Valor!);
        }

        return Resultado<IReadOnlyList<ItemNota>>.Sucesso(itens);
    }

    private static NotaFiscalDto ParaDto(NotaFiscal nota) => new(
        nota.Id,
        nota.Numero,
        nota.Status.ParaValorBanco(),
        nota.Itens.Select(item => new ItemNotaDto(
            item.Id,
            item.ProdutoId,
            item.ProdutoCodigo,
            item.ProdutoDescricao,
            item.Quantidade)).ToArray(),
        nota.CriadoEm,
        nota.AtualizadoEm,
        nota.FechadaEm);
}
