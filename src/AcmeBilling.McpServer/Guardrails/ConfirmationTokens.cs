using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace AcmeBilling.McpServer.Guardrails;

/// <summary>
/// Binds a write to the dry run the caller saw. The token is an HMAC over the exact action (tenant, user, tool,
/// arguments and the previewed content) with an expiry, so it cannot be reused for other arguments, another
/// user or changed content. The key is random per process.
/// </summary>
public sealed class ConfirmationTokens(TimeProvider clock, IOptions<GuardrailOptions> options)
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    public (string Token, DateTimeOffset ExpiresAt) Issue(string action)
    {
        var expiresAt = clock.GetUtcNow().Add(options.Value.ConfirmationTokenLifetime);
        var expiry = expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return ($"{expiry}.{Sign(expiry, action)}", expiresAt);
    }

    public bool IsValid(string? token, string action)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 2 } || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var expiry))
        {
            return false;
        }

        if (clock.GetUtcNow().ToUnixTimeSeconds() > expiry)
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Sign(parts[0], action));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(parts[1]));
    }

    private string Sign(string expiry, string action) =>
        Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(expiry + "|" + action)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
