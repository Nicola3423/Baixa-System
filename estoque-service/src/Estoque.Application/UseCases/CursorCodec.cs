using System.Text;
using Estoque.Domain.Common;
using Estoque.Domain.ValueObjects;

namespace Estoque.Application.UseCases;

public static class CursorCodec
{
    private const string Prefixo = "v1:";
    private const int TamanhoMaximoCodificado = 512;
    private static readonly UTF8Encoding Utf8Estrito = new(false, true);

    public static string Codificar(ProdutoCodigo codigo)
    {
        var bytes = Encoding.UTF8.GetBytes(Prefixo + codigo.Valor);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static Resultado<ProdutoCodigo?> Decodificar(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return Resultado<ProdutoCodigo?>.Sucesso(null);
        }

        if (cursor.Length > TamanhoMaximoCodificado)
        {
            return Resultado<ProdutoCodigo?>.Falha(ErrosDominio.CursorInvalido);
        }

        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            var decodificado = Utf8Estrito.GetString(Convert.FromBase64String(base64));
            if (!decodificado.StartsWith(Prefixo, StringComparison.Ordinal))
            {
                return Resultado<ProdutoCodigo?>.Falha(ErrosDominio.CursorInvalido);
            }

            var codigo = ProdutoCodigo.Criar(decodificado[Prefixo.Length..]);
            return codigo.EhFalha
                ? Resultado<ProdutoCodigo?>.Falha(ErrosDominio.CursorInvalido)
                : Resultado<ProdutoCodigo?>.Sucesso(codigo.Valor);
        }
        catch (FormatException)
        {
            return Resultado<ProdutoCodigo?>.Falha(ErrosDominio.CursorInvalido);
        }
        catch (DecoderFallbackException)
        {
            return Resultado<ProdutoCodigo?>.Falha(ErrosDominio.CursorInvalido);
        }
    }
}
