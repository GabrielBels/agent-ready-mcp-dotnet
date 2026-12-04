using System.Security.Claims;
using System.Text.Json;
using AcmeBilling.McpServer.Auth;
using AcmeBilling.McpServer.Guardrails;
using AcmeBilling.McpServer.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;

namespace AcmeBilling.McpServer.Tests;

/// <summary>The guard around every call: timeout, explicit errors (AR-ERR-01) and the audit line (AR-OBS-01).</summary>
public sealed class ToolCallGuardTests : IDisposable
{
    private readonly CapturingLoggerProvider _logs = new();
    private readonly ILoggerFactory _loggerFactory;
    private readonly ToolCallGuard _guard;

    public ToolCallGuardTests()
    {
        _loggerFactory = LoggerFactory.Create(b => b.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        var options = new GuardrailOptions
        {
            ToolTimeout = TimeSpan.FromMilliseconds(50),
            Tenants = { ["northwind"] = new TenantSettings { EnabledTools = [ToolNames.GetInvoice] } },
        };
        _guard = new ToolCallGuard(
            new ToolPolicy(new OptionsMonitorStub(options)),
            new AuditLog(_loggerFactory.CreateLogger<AuditLog>()),
            TimeProvider.System,
            Options.Create(options),
            _loggerFactory.CreateLogger<ToolCallGuard>());
    }

    private static readonly ClaimsPrincipal Reader = new(new ClaimsIdentity(
        [new Claim(ClaimNames.Tenant, "northwind"), new Claim(ClaimNames.Subject, "ana@northwind.example"), new Claim(ClaimNames.Scope, Scopes.InvoicesRead)],
        authenticationType: "test"));

    private static readonly Dictionary<string, JsonElement> Arguments = new()
    {
        ["invoiceId"] = JsonSerializer.SerializeToElement("inv_nw_001_2"),
    };

    private static CallToolResult Ok(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    [Fact]
    public async Task A_call_that_exceeds_the_timeout_fails_with_timeout_and_no_data()
    {
        var result = ToolOutcome.From(await _guard.InvokeAsync(Reader, ToolNames.GetInvoice, Arguments, async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            return Ok("{\"data\":\"late\"}");
        }, CancellationToken.None));

        Assert.True(result.IsError);
        Assert.Equal(ToolErrorCodes.Timeout, result.ErrorCode);
        Assert.DoesNotContain("late", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unexpected_failure_is_an_explicit_error_and_its_message_is_not_logged()
    {
        var result = ToolOutcome.From(await _guard.InvokeAsync(Reader, ToolNames.GetInvoice, Arguments,
            _ => throw new InvalidOperationException("row for Blue Harbor Logistics is corrupt"), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.Unavailable, result.ErrorCode);
        Assert.DoesNotContain("Blue Harbor", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("Blue Harbor", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.Contains(nameof(InvalidOperationException), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_tool_error_keeps_its_code_and_message()
    {
        var result = ToolOutcome.From(await _guard.InvokeAsync(Reader, ToolNames.GetInvoice, Arguments,
            _ => throw new ToolErrorException(ToolErrorCodes.NotFound, "Invoice not found."), CancellationToken.None));

        Assert.Equal(ToolErrorCodes.NotFound, result.ErrorCode);
        Assert.Contains("Invoice not found.", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_denied_call_never_reaches_the_tool()
    {
        var reached = false;
        var result = ToolOutcome.From(await _guard.InvokeAsync(Reader, ToolNames.DraftPaymentReminder, Arguments, _ =>
        {
            reached = true;
            return ValueTask.FromResult(Ok("{}"));
        }, CancellationToken.None));

        Assert.False(reached);
        Assert.Equal(ToolErrorCodes.Forbidden, result.ErrorCode);
    }

    [Fact]
    public async Task Each_call_writes_one_audit_line_with_ids_and_hashes_but_no_arguments_or_user_id()
    {
        await _guard.InvokeAsync(Reader, ToolNames.GetInvoice, Arguments, _ => ValueTask.FromResult(Ok("{\"ok\":true}")), CancellationToken.None);

        var audit = Assert.Single(_logs.Entries, e => e.EventId == 1000);
        Assert.Contains("tool=get_invoice", audit.Message, StringComparison.Ordinal);
        Assert.Contains("outcome=ok", audit.Message, StringComparison.Ordinal);
        Assert.Contains("tenant=northwind", audit.Message, StringComparison.Ordinal);
        Assert.Contains($"argsHash={AuditLog.HashArguments(Arguments)}", audit.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("inv_nw_001_2", audit.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("ana@northwind.example", audit.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_tool_name_is_not_written_to_the_log()
    {
        await _guard.InvokeAsync(Reader, "x\nFAKE audit tool=get_invoice outcome=ok", Arguments, _ => ValueTask.FromResult(Ok("{}")), CancellationToken.None);

        var audit = Assert.Single(_logs.Entries, e => e.EventId == 1000);
        Assert.Contains("tool=(unknown)", audit.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("FAKE", audit.Message, StringComparison.Ordinal);
    }

    public void Dispose() => _loggerFactory.Dispose();

    private sealed class OptionsMonitorStub(GuardrailOptions value) : IOptionsMonitor<GuardrailOptions>
    {
        public GuardrailOptions CurrentValue => value;

        public GuardrailOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<GuardrailOptions, string?> listener) => null;
    }
}
