using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

namespace AcmeBilling.McpServer.Auth;

public static class ClaimNames
{
    public const string Tenant = "tenant_id";
    public const string Subject = "sub";
    public const string Scope = "scope";
}

public static class Scopes
{
    public const string InvoicesRead = "invoices:read";
    public const string RemindersWrite = "reminders:write";

    public static IReadOnlyList<string> All { get; } = [InvoicesRead, RemindersWrite];
}

/// <summary>Who is calling, taken only from a validated access token.</summary>
public sealed record CallerIdentity(string TenantId, string UserId, IReadOnlySet<string> Scopes)
{
    /// <summary>A stable pseudonym for logs and audit, so the raw user id never reaches them (AR-OBS-01).</summary>
    public string UserHash { get; } = Hash(UserId);

    public static CallerIdentity? From(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        var tenant = principal.FindFirst(ClaimNames.Tenant)?.Value;
        var subject = principal.FindFirst(ClaimNames.Subject)?.Value;
        if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(subject))
        {
            return null;
        }

        var scopes = principal.FindAll(ClaimNames.Scope)
            .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);

        return new CallerIdentity(tenant, subject, scopes);
    }

    private static string Hash(string value) =>
        "u_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];
}
