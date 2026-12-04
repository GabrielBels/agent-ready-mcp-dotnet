using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AcmeBilling.McpServer.Guardrails;

/// <summary>One line per tool call (AR-OBS-01). Holds ids, hashes and sizes only: never arguments, results or personal data.</summary>
public sealed record AuditEntry(
    string CorrelationId,
    string Tool,
    string? TenantId,
    string? UserHash,
    string Outcome,
    string? ErrorCode,
    string ArgumentsHash,
    int ResultChars,
    long LatencyMs);

public sealed partial class AuditLog(ILogger<AuditLog> logger)
{
    public void Record(AuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        LogToolCall(logger, entry.Tool, entry.Outcome, entry.ErrorCode ?? "-", entry.TenantId ?? "-", entry.UserHash ?? "-",
            entry.ArgumentsHash, entry.ResultChars, entry.LatencyMs, entry.CorrelationId);
    }

    /// <summary>SHA-256 of the arguments in canonical form (keys sorted), truncated. Lets you match calls without storing them.</summary>
    public static string HashArguments(IDictionary<string, JsonElement>? arguments)
    {
        var canonical = arguments is null
            ? "{}"
            : JsonSerializer.Serialize(new SortedDictionary<string, JsonElement>(arguments, StringComparer.Ordinal));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..16];
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information,
        Message = "audit tool={Tool} outcome={Outcome} error={ErrorCode} tenant={TenantId} user={UserHash} argsHash={ArgumentsHash} resultChars={ResultChars} latencyMs={LatencyMs} correlationId={CorrelationId}")]
    private static partial void LogToolCall(ILogger logger, string tool, string outcome, string errorCode, string tenantId,
        string userHash, string argumentsHash, int resultChars, long latencyMs, string correlationId);
}
