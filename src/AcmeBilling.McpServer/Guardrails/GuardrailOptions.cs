namespace AcmeBilling.McpServer.Guardrails;

public sealed class GuardrailOptions
{
    /// <summary>Wall-clock limit for one tool call. The call fails with "timeout"; nothing partial is returned.</summary>
    public TimeSpan ToolTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Output budget in characters for the rows of one result (AR-TOOL-02).</summary>
    public int MaxResultChars { get; set; } = 8_000;

    /// <summary>How long a dry-run confirmation token stays valid.</summary>
    public TimeSpan ConfirmationTokenLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Per-tenant allow-list of tools (AR-TOOL-01). A tenant missing here gets no tools.</summary>
    public Dictionary<string, TenantSettings> Tenants { get; set; } = new(StringComparer.Ordinal);
}

public sealed class TenantSettings
{
    public List<string> EnabledTools { get; set; } = [];
}
