using System.Text;
using Estoque.Domain.Common;
using Estoque.Domain.ValueObjects;

namespace Estoque.Application.UseCases;

public static class CursorCodec
{
    private const string Prefix = "v1:";
    private const int MaxEncodedLength = 512;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string Encode(ProdutoCodigo codigo)
    {
        var bytes = Encoding.UTF8.GetBytes(Prefix + codigo.Value);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static Result<ProdutoCodigo?> Decode(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return Result<ProdutoCodigo?>.Success(null);
        }

        if (cursor.Length > MaxEncodedLength)
        {
            return Result<ProdutoCodigo?>.Failure(Errors.InvalidCursor);
        }

        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            var decoded = StrictUtf8.GetString(Convert.FromBase64String(base64));
            if (!decoded.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Result<ProdutoCodigo?>.Failure(Errors.InvalidCursor);
            }

            var codigo = ProdutoCodigo.Create(decoded[Prefix.Length..]);
            return codigo.IsFailure
                ? Result<ProdutoCodigo?>.Failure(Errors.InvalidCursor)
                : Result<ProdutoCodigo?>.Success(codigo.Value);
        }
        catch (FormatException)
        {
            return Result<ProdutoCodigo?>.Failure(Errors.InvalidCursor);
        }
        catch (DecoderFallbackException)
        {
            return Result<ProdutoCodigo?>.Failure(Errors.InvalidCursor);
        }
    }
}
