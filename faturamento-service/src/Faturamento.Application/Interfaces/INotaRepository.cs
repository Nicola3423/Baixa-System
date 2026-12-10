using Faturamento.Domain.Common;
using Faturamento.Domain.Entities;

namespace Faturamento.Application.Interfaces;

public interface INotaRepository
{
    Task<Resultado<NotaFiscal>> CriarAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken);

    Task<Resultado<NotaFiscal>> ObterPorIdAsync(
        Guid id,
        CancellationToken cancellationToken);

    Task<Resultado<IReadOnlyList<NotaFiscal>>> ListarAsync(
        long? antesDoNumero,
        int quantidade,
        CancellationToken cancellationToken);

    Task<Resultado<NotaFiscal>> SubstituirItensAsync(
        Guid id,
        IReadOnlyList<ItemNota> itens,
        DateTimeOffset agora,
        CancellationToken cancellationToken);

    Task<Resultado> ExcluirAsync(
        Guid id,
        CancellationToken cancellationToken);
}
