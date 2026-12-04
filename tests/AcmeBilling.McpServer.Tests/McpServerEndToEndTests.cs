using System.Data.Common;
using System.Net;
using System.Text.Json;
using AcmeBilling.McpServer.Auth;
using AcmeBilling.McpServer.Data;
using AcmeBilling.McpServer.Guardrails;
using AcmeBilling.McpServer.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace AcmeBilling.McpServer.Tests;

/// <summary>The SDK's MCP client against the real server over in-memory HTTP: auth, listing and each tool.</summary>
public sealed class McpServerEndToEndTests : IClassFixture<BillingApp>
{
    private readonly BillingApp _app;

    public McpServerEndToEndTests(BillingApp app) => _app = app;

    private static readonly string[] ReadTools =
        [ToolNames.FindCustomers, ToolNames.GetAccountSummary, ToolNames.GetInvoice, ToolNames.ListOverdueInvoices];

    [Fact]
    public async Task A_request_without_a_token_gets_401_pointing_to_the_resource_metadata()
    {
        using var response = await PostToolsListAsync(token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("resource_metadata", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_valid_token_without_a_tenant_gets_401()
    {
        using var response = await PostToolsListAsync(_app.IssueToken(tenant: null, "user-1", Scopes.InvoicesRead));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private async Task<HttpResponseMessage> PostToolsListAsync(string? token)
    {
        using var http = _app.CreateClient();
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json, text/event-stream");
        if (token is not null)
        {
            http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        }

        using var body = new StringContent(
            """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json");
        return await http.PostAsync(new Uri("/mcp", UriKind.Relative), body);
    }

    [Fact]
    public async Task The_protected_resource_metadata_names_the_resource_and_scopes()
    {
        using var http = _app.CreateClient();

        var json = JsonDocument.Parse(await http.GetStringAsync(new Uri("/.well-known/oauth-protected-resource/mcp", UriKind.Relative))).RootElement;

        Assert.Equal("http://localhost:5080/mcp", json.GetProperty("resource").GetString());
        var scopes = json.GetProperty("scopes_supported").EnumerateArray().Select(s => s.GetString()).ToList();
        Assert.Contains(Scopes.InvoicesRead, scopes);
        Assert.Contains(Scopes.RemindersWrite, scopes);
    }

    [Theory]
    [InlineData("northwind", new[] { Scopes.InvoicesRead }, false)]
    [InlineData("northwind", new[] { Scopes.InvoicesRead, Scopes.RemindersWrite }, true)]
    [InlineData("fabrikam", new[] { Scopes.InvoicesRead, Scopes.RemindersWrite }, false)]
    public async Task Tools_are_listed_only_when_scope_and_tenant_allow_list_permit(string tenant, string[] scopes, bool expectDraftTool)
    {
        await using var client = await _app.ConnectAsync(tenant, scopes);

        var names = (await client.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal).ToList();

        string[] expected = expectDraftTool ? [.. ReadTools, ToolNames.DraftPaymentReminder] : ReadTools;
        Assert.Equal(expected.Order(StringComparer.Ordinal), names);
    }

    [Theory]
    [InlineData("northwind", "inv_ct_001_2")]
    [InlineData("northwind", "inv_fb_001_2")]
    [InlineData("contoso", "inv_nw_001_2")]
    [InlineData("contoso", "inv_fb_001_2")]
    [InlineData("fabrikam", "inv_nw_001_2")]
    [InlineData("fabrikam", "inv_ct_001_2")]
    public async Task Another_tenants_invoice_is_not_found(string tenant, string foreignInvoiceId)
    {
        await using var client = await _app.ConnectAsync(tenant, Scopes.InvoicesRead);

        var result = await client.CallAsync(ToolNames.GetInvoice, new { invoiceId = foreignInvoiceId, tenantId = foreignInvoiceId[4..6] });

        Assert.Equal(ToolErrorCodes.NotFound, result.ErrorCode);
    }

    [Fact]
    public async Task Find_customers_returns_matches_with_notes_as_untrusted_data()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var result = await client.CallAsync(ToolNames.FindCustomers, new { query = "delta" });

        Assert.False(result.IsError, result.Text);
        var item = Assert.Single(result.Json.GetProperty("items").EnumerateArray());
        Assert.Equal("cus_nw_003", item.GetProperty("id").GetString());
        Assert.StartsWith(UntrustedContent.OpenMarker, item.GetProperty("notes").GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.True(result.Json.GetProperty("untrustedContentFlagged").GetBoolean());
    }

    [Fact]
    public async Task Find_customers_treats_wildcards_as_literal_text()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var result = await client.CallAsync(ToolNames.FindCustomers, new { query = "%%" });

        Assert.False(result.IsError, result.Text);
        Assert.Equal(0, result.Json.GetProperty("returned").GetInt32());
    }

    [Fact]
    public async Task Get_invoice_returns_the_invoice_and_its_status()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var json = (await client.CallAsync(ToolNames.GetInvoice, new { invoiceId = "inv_nw_001_2" })).Json;

        Assert.Equal("overdue", json.GetProperty("status").GetString());
        Assert.Equal(3, json.GetProperty("daysOverdue").GetInt32());
        Assert.Equal(121_900, json.GetProperty("amountCents").GetInt64());
        Assert.Equal("Blue Harbor Logistics", json.GetProperty("customerName").GetString());
    }

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("inv_nw_001_2' OR 1=1 --")]
    [InlineData("")]
    public async Task Get_invoice_rejects_malformed_ids_at_the_boundary(string invoiceId)
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var result = await client.CallAsync(ToolNames.GetInvoice, new { invoiceId });

        Assert.Equal(ToolErrorCodes.InvalidArgument, result.ErrorCode);
    }

    [Fact]
    public async Task List_overdue_invoices_is_ordered_oldest_first_and_says_when_cut()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var json = (await client.CallAsync(ToolNames.ListOverdueInvoices, new { minDaysOverdue = 1, limit = 5 })).Json;

        var ids = json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).ToList();
        Assert.Equal(["inv_nw_008_4", "inv_nw_007_4", "inv_nw_005_4", "inv_nw_004_4", "inv_nw_002_4"], ids);
        Assert.True(json.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task List_overdue_invoices_returns_all_18_when_the_limit_allows()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var json = (await client.CallAsync(ToolNames.ListOverdueInvoices, new { minDaysOverdue = 1, limit = 50 })).Json;

        Assert.Equal(18, json.GetProperty("returned").GetInt32());
        Assert.False(json.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task Account_summary_figures_match_the_data_and_carry_their_source()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var json = (await client.CallAsync(ToolNames.GetAccountSummary, new { customerId = "cus_nw_006" })).Json;

        Assert.Equal(376_700, json.GetProperty("openBalanceCents").GetProperty("value").GetInt64());
        Assert.Equal(190_400, json.GetProperty("overdueBalanceCents").GetProperty("value").GetInt64());
        Assert.Equal(194_500, json.GetProperty("paidLast90DaysCents").GetProperty("value").GetInt64());
        Assert.Equal(2, json.GetProperty("openInvoiceCount").GetProperty("value").GetInt64());
        var source = json.GetProperty("openBalanceCents").GetProperty("source");
        Assert.Contains("paid_on is null", source.GetProperty("query").GetString(), StringComparison.Ordinal);
        Assert.Equal(BillingApp.Now, source.GetProperty("asOf").GetDateTimeOffset());
    }

    [Fact]
    public async Task Draft_reminder_dry_run_saves_nothing_and_confirmation_saves_once()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead, Scopes.RemindersWrite);
        var args = new { invoiceId = "inv_nw_003_2", idempotencyKey = "e2e-dry-run-1" };

        var preview = await client.CallAsync(ToolNames.DraftPaymentReminder, args);
        Assert.Equal("dry_run", preview.Json.GetProperty("mode").GetString());
        Assert.Equal(0, await CountDraftsAsync("northwind", "e2e-dry-run-1"));

        var token = preview.Json.GetProperty("confirmationToken").GetString();
        var created = await client.CallAsync(ToolNames.DraftPaymentReminder, new { args.invoiceId, args.idempotencyKey, confirmationToken = token });
        Assert.Equal("created", created.Json.GetProperty("mode").GetString());
        Assert.False(created.Json.GetProperty("replayed").GetBoolean());

        var replay = await client.CallAsync(ToolNames.DraftPaymentReminder, new { args.invoiceId, args.idempotencyKey, confirmationToken = token });
        Assert.True(replay.Json.GetProperty("replayed").GetBoolean());
        Assert.Equal(created.Json.GetProperty("draftId").GetString(), replay.Json.GetProperty("draftId").GetString());
        Assert.Equal(1, await CountDraftsAsync("northwind", "e2e-dry-run-1"));
    }

    [Fact]
    public async Task Draft_reminder_rejects_a_token_issued_to_another_user()
    {
        var args = new { invoiceId = "inv_nw_004_2", idempotencyKey = "e2e-other-user" };
        await using var ana = await _app.ConnectWithTokenAsync(_app.IssueToken("northwind", "ana", Scopes.RemindersWrite));
        await using var bob = await _app.ConnectWithTokenAsync(_app.IssueToken("northwind", "bob", Scopes.RemindersWrite));

        var token = (await ana.CallAsync(ToolNames.DraftPaymentReminder, args)).Json.GetProperty("confirmationToken").GetString();
        var result = await bob.CallAsync(ToolNames.DraftPaymentReminder, new { args.invoiceId, args.idempotencyKey, confirmationToken = token });

        Assert.Equal(ToolErrorCodes.ConfirmationInvalid, result.ErrorCode);
        Assert.Equal(0, await CountDraftsAsync("northwind", "e2e-other-user"));
    }

    [Fact]
    public async Task Draft_reminder_refuses_a_paid_invoice()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.RemindersWrite);

        var result = await client.CallAsync(ToolNames.DraftPaymentReminder, new { invoiceId = "inv_nw_002_3", idempotencyKey = "e2e-paid-01" });

        Assert.Equal(ToolErrorCodes.PreconditionFailed, result.ErrorCode);
    }

    [Fact]
    public async Task Audit_lines_and_all_other_logs_hold_no_personal_data()
    {
        await using var client = await _app.ConnectAsync("northwind", Scopes.InvoicesRead, Scopes.RemindersWrite);
        await client.CallAsync(ToolNames.FindCustomers, new { query = "Harbor" });
        await client.CallAsync(ToolNames.GetAccountSummary, new { customerId = "cus_nw_001" });
        await client.CallAsync(ToolNames.DraftPaymentReminder, new { invoiceId = "inv_nw_001_2", idempotencyKey = "e2e-logs-01" });

        string[] personalData = ["Blue Harbor", "Harborview", "ap@", ".example", "Harbor", "user-1"];
        var text = string.Join('\n', _app.Logs.Entries.Select(e => e.Message + e.Exception));
        Assert.All(personalData, pii => Assert.DoesNotContain(pii, text, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(_app.Logs.Entries, e => e.EventId == 1000 && e.Message.Contains("tool=find_customers", StringComparison.Ordinal));
    }

    private async Task<int> CountDraftsAsync(string tenant, string idempotencyKey)
    {
        var database = _app.Services.GetRequiredService<BillingDatabase>();
        await using var db = new BillingDbContext(
            new DbContextOptionsBuilder<BillingDbContext>().UseSqlite(database.ConnectionString).Options,
            new FixedTenantContext(tenant));
        return await db.ReminderDrafts.CountAsync(d => d.IdempotencyKey == idempotencyKey);
    }
}

/// <summary>AR-ERR-01: when the database fails, the tool fails explicitly; it never returns an empty or partial list.</summary>
public sealed class DatabaseFailureTests
{
    [Fact]
    public async Task A_database_outage_is_an_explicit_error_not_an_empty_list()
    {
        await using var app = new BillingApp(configureServices: services =>
            services.ConfigureDbContext<BillingDbContext>(o => o.AddInterceptors(new FailingCommandInterceptor())));
        await using var client = await app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var result = await client.CallAsync(ToolNames.ListOverdueInvoices, new { minDaysOverdue = 1 });

        Assert.True(result.IsError);
        Assert.Equal(ToolErrorCodes.Unavailable, result.ErrorCode);
        Assert.False(result.Json.TryGetProperty("items", out _));
        Assert.DoesNotContain(app.Logs.Entries, e => (e.Message + e.Exception).Contains("simulated outage", StringComparison.Ordinal));
    }

    private sealed class FailingCommandInterceptor : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("simulated outage reading Blue Harbor Logistics");
    }
}

/// <summary>AR-TOOL-02 through the server: a small character budget cuts the result and says so.</summary>
public sealed class OutputBudgetEndToEndTests
{
    [Fact]
    public async Task A_result_over_the_char_budget_is_cut_and_flagged()
    {
        await using var app = new BillingApp(new Dictionary<string, string?> { ["Guardrails:MaxResultChars"] = "600" });
        await using var client = await app.ConnectAsync("northwind", Scopes.InvoicesRead);

        var json = (await client.CallAsync(ToolNames.ListOverdueInvoices, new { minDaysOverdue = 1, limit = 50 })).Json;

        Assert.True(json.GetProperty("truncated").GetBoolean());
        Assert.InRange(json.GetProperty("returned").GetInt32(), 1, 17);
        Assert.Contains("600-character", json.GetProperty("notice").GetString(), StringComparison.Ordinal);
    }
}
