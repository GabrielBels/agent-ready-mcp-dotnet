using AcmeBilling.McpServer.Auth;
using Microsoft.Extensions.Options;

namespace AcmeBilling.McpServer.Guardrails;

public static class ToolNames
{
    public const string FindCustomers = "find_customers";
    public const string GetInvoice = "get_invoice";
    public const string ListOverdueInvoices = "list_overdue_invoices";
    public const string GetAccountSummary = "get_account_summary";
    public const string DraftPaymentReminder = "draft_payment_reminder";
}

/// <summary>The scope each tool needs (AR-ID-02). A tool missing from this map is never callable.</summary>
public static class ToolCatalog
{
    public static IReadOnlyDictionary<string, string> RequiredScope { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ToolNames.FindCustomers] = Scopes.InvoicesRead,
        [ToolNames.GetInvoice] = Scopes.InvoicesRead,
        [ToolNames.ListOverdueInvoices] = Scopes.InvoicesRead,
        [ToolNames.GetAccountSummary] = Scopes.InvoicesRead,
        [ToolNames.DraftPaymentReminder] = Scopes.RemindersWrite,
    };
}

public sealed record PolicyDecision(bool Allowed, string Reason)
{
    public static PolicyDecision Allow { get; } = new(true, "allowed");

    public static PolicyDecision Deny(string reason) => new(false, reason);
}

/// <summary>Deny by default: a call is allowed only when every check passes (AR-ID-02, AR-TOOL-01).</summary>
public sealed class ToolPolicy(IOptionsMonitor<GuardrailOptions> options)
{
    public PolicyDecision Evaluate(CallerIdentity? caller, string? toolName)
    {
        if (caller is null)
        {
            return PolicyDecision.Deny("The caller is not authenticated with a tenant.");
        }

        if (toolName is null || !ToolCatalog.RequiredScope.TryGetValue(toolName, out var scope))
        {
            return PolicyDecision.Deny("Unknown tool.");
        }

        if (!options.CurrentValue.Tenants.TryGetValue(caller.TenantId, out var tenant))
        {
            return PolicyDecision.Deny("The tenant is not provisioned for agent access.");
        }

        if (!tenant.EnabledTools.Contains(toolName, StringComparer.Ordinal))
        {
            return PolicyDecision.Deny("This tool is not enabled for the tenant.");
        }

        if (!caller.Scopes.Contains(scope))
        {
            return PolicyDecision.Deny($"The access token lacks the '{scope}' scope.");
        }

        return PolicyDecision.Allow;
    }
}
