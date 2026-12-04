using AcmeBilling.McpServer.Auth;
using AcmeBilling.McpServer.Guardrails;
using Microsoft.Extensions.Options;

namespace AcmeBilling.McpServer.Tests;

/// <summary>AR-ID-02 and AR-TOOL-01: deny by default; every check must pass.</summary>
public sealed class ToolPolicyTests
{
    private static readonly ToolPolicy Policy = new(new StaticOptionsMonitor(new GuardrailOptions
    {
        Tenants =
        {
            ["northwind"] = new TenantSettings { EnabledTools = [ToolNames.GetInvoice, ToolNames.DraftPaymentReminder] },
            ["fabrikam"] = new TenantSettings { EnabledTools = [ToolNames.GetInvoice] },
        },
    }));

    private static CallerIdentity Caller(string tenant, params string[] scopes) =>
        new(tenant, "user-1", scopes.ToHashSet(StringComparer.Ordinal));

    [Fact]
    public void Allows_an_enabled_tool_with_its_scope() =>
        Assert.True(Policy.Evaluate(Caller("northwind", Scopes.InvoicesRead), ToolNames.GetInvoice).Allowed);

    [Fact]
    public void Denies_without_a_caller() =>
        Assert.False(Policy.Evaluate(null, ToolNames.GetInvoice).Allowed);

    [Fact]
    public void Denies_an_unknown_tool_even_with_every_scope() =>
        Assert.False(Policy.Evaluate(Caller("northwind", [.. Scopes.All]), "delete_customer").Allowed);

    [Fact]
    public void Denies_a_tenant_that_is_not_provisioned() =>
        Assert.False(Policy.Evaluate(Caller("initech", [.. Scopes.All]), ToolNames.GetInvoice).Allowed);

    [Fact]
    public void Denies_a_tool_not_on_the_tenant_allow_list() =>
        Assert.False(Policy.Evaluate(Caller("fabrikam", [.. Scopes.All]), ToolNames.DraftPaymentReminder).Allowed);

    [Theory]
    [InlineData(ToolNames.GetInvoice, Scopes.RemindersWrite)]
    [InlineData(ToolNames.DraftPaymentReminder, Scopes.InvoicesRead)]
    public void Denies_a_tool_without_its_scope(string tool, string otherScope)
    {
        var decision = Policy.Evaluate(Caller("northwind", otherScope), tool);

        Assert.False(decision.Allowed);
        Assert.Contains("scope", decision.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_tool_has_a_required_scope_that_is_published() =>
        Assert.All(ToolCatalog.RequiredScope.Values, scope => Assert.Contains(scope, Scopes.All));

    private sealed class StaticOptionsMonitor(GuardrailOptions value) : IOptionsMonitor<GuardrailOptions>
    {
        public GuardrailOptions CurrentValue => value;

        public GuardrailOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<GuardrailOptions, string?> listener) => null;
    }
}
