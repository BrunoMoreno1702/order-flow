using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OrderFlow.Domain.Orders;

/// <summary>
/// Impressão digital do payload da requisição, gravada junto com a chave de idempotência.
/// Mesma chave e mesmo hash é replay; mesma chave e hash diferente é conflito.
/// O payload é canonizado antes, então "aapl"/2.50 e "AAPL"/2.5 são a mesma requisição.
/// </summary>
public static class IdempotencyHash
{
    public static string Compute(string ticker, decimal quantity)
    {
        var canonical = string.Join(
            '|',
            OrderRules.NormalizeTicker(ticker),
            OrderRules.Normalize(quantity).ToString(CultureInfo.InvariantCulture));

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
