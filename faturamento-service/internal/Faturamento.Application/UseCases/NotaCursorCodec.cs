using System.Globalization;
using System.Text;
using Faturamento.Domain.Common;

namespace Faturamento.Application.UseCases;

public static class NotaCursorCodec
{
    private const string Prefix = "v1:";
    private const int MaxEncodedLength = 64;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string Encode(long numero)
    {
        var value = Prefix + numero.ToString(CultureInfo.InvariantCulture);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static Result<long?> Decode(string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return Result<long?>.Success(null);
        }

        if (cursor.Length > MaxEncodedLength)
        {
            return Result<long?>.Failure(Errors.InvalidCursor);
        }

        try
        {
            var base64 = cursor.Replace('-', '+').Replace('_', '/');
            base64 = base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
            var decoded = StrictUtf8.GetString(Convert.FromBase64String(base64));
            if (!decoded.StartsWith(Prefix, StringComparison.Ordinal) ||
                !long.TryParse(
                    decoded.AsSpan(Prefix.Length),
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var numero) ||
                numero <= 0)
            {
                return Result<long?>.Failure(Errors.InvalidCursor);
            }

            return Result<long?>.Success(numero);
        }
        catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
        {
            return Result<long?>.Failure(Errors.InvalidCursor);
        }
    }
}
