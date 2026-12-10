using System.Globalization;
using System.Text;
using Faturamento.Domain.Common;

namespace Faturamento.Application.UseCases;

public static class NotaCursorCodec
{
    private const string Prefixo = "v1:";
    private const int TamanhoMaximoCodificado = 64;
    private static readonly UTF8Encoding Utf8Estrito = new(false, true);

    public static string Codificar(long numero)
    {
        var valor = Prefixo + numero.ToString(CultureInfo.InvariantCulture);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(valor))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static Resultado<long?> Decodificar(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return Resultado<long?>.Sucesso(null);
        }

        if (cursor.Length > TamanhoMaximoCodificado)
        {
            return Resultado<long?>.Falha(ErrosDominio.CursorInvalido);
        }

        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            var decodificado = Utf8Estrito.GetString(Convert.FromBase64String(base64));
            if (!decodificado.StartsWith(Prefixo, StringComparison.Ordinal) ||
                !long.TryParse(
                    decodificado.AsSpan(Prefixo.Length),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var numero) ||
                numero <= 0)
            {
                return Resultado<long?>.Falha(ErrosDominio.CursorInvalido);
            }

            return Resultado<long?>.Sucesso(numero);
        }
        catch (Exception excecao) when (excecao is FormatException or DecoderFallbackException)
        {
            return Resultado<long?>.Falha(ErrosDominio.CursorInvalido);
        }
    }
}
