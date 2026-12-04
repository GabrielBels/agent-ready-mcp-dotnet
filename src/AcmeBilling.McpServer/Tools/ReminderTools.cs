using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AcmeBilling.McpServer.Auth;
using AcmeBilling.McpServer.Data;
using AcmeBilling.McpServer.Guardrails;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AcmeBilling.McpServer.Tools;

public sealed record ReminderPreview(string InvoiceId, string To, string Subject, string Body);

public sealed record ReminderResult(
    string Mode,
    string? DraftId,
    bool Replayed,
    ReminderPreview Draft,
    string? ConfirmationToken,
    DateTimeOffset? ConfirmationExpiresAt,
    string NextStep);

/// <summary>
/// The only side-effecting tool, and it only writes a draft: sending stays outside the model's reach by design.
/// Fail closed: the first call is a dry run that saves nothing; saving needs the confirmation token from that
/// dry run, bound to the same caller, arguments and content. The idempotency key makes retries safe.
/// </summary>
[McpServerToolType]
public sealed class ReminderTools(BillingDbContext db, TimeProvider clock, ConfirmationTokens confirmations)
{
    public const string DryRun = "dry_run";
    public const string Created = "created";

    [McpServerTool(Name = ToolNames.DraftPaymentReminder, ReadOnly = false, Idempotent = true, Destructive = false, OpenWorld = false)]
    [Description("Prepare a payment reminder for one of your unpaid invoices as a DRAFT; it never sends anything. Step 1: call without confirmationToken to get a preview (nothing is saved). Step 2: after the user approves the preview, call again with the same arguments plus the confirmationToken to save the draft. Reusing an idempotencyKey returns the draft already saved for it.")]
    public async Task<ReminderResult> DraftPaymentReminder(
        RequestContext<CallToolRequestParams> context,
        [Description("Invoice id, such as inv_nw_001_2.")] string invoiceId,
        [Description("Client-chosen key, 8 to 64 characters of letters, digits, '-' or '_'. Same key, same draft.")] string idempotencyKey,
        [Description("Token from the dry-run preview. Omit it to get the preview.")] string? confirmationToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var id = Validate.Id(invoiceId, "inv", nameof(invoiceId));
        var key = Validate.IdempotencyKey(idempotencyKey, nameof(idempotencyKey));
        var caller = CallerIdentity.From(context.User)
            ?? throw new ToolErrorException(ToolErrorCodes.Forbidden, "The caller is not authenticated with a tenant.");

        var existing = await db.ReminderDrafts.SingleOrDefaultAsync(d => d.IdempotencyKey == key, cancellationToken);
        if (existing is not null)
        {
            return Replay(existing, id);
        }

        var invoice = await db.Invoices.Include(i => i.Customer)
            .SingleOrDefaultAsync(i => i.Id == id, cancellationToken)
            ?? throw new ToolErrorException(ToolErrorCodes.NotFound, "Invoice not found.");
        if (invoice.PaidOn is not null)
        {
            throw new ToolErrorException(ToolErrorCodes.PreconditionFailed, "The invoice is already paid; no reminder was drafted.");
        }

        var preview = Compose(invoice);
        var action = string.Join('|', caller.TenantId, caller.UserHash, ToolNames.DraftPaymentReminder, id, key, Fingerprint(preview));

        if (confirmationToken is null)
        {
            var (token, expiresAt) = confirmations.Issue(action);
            return new ReminderResult(DryRun, null, false, preview, token, expiresAt,
                "Nothing was saved. Show this preview to the user. If they approve, call draft_payment_reminder again with the same arguments and this confirmationToken.");
        }

        if (!confirmations.IsValid(confirmationToken, action))
        {
            throw new ToolErrorException(ToolErrorCodes.ConfirmationInvalid,
                "The confirmation token is invalid, expired, or was issued for other arguments or content. Call again without confirmationToken for a fresh preview.");
        }

        var draft = new ReminderDraft
        {
            Id = DraftId(caller.TenantId, key),
            InvoiceId = id,
            IdempotencyKey = key,
            To = preview.To,
            Subject = preview.Subject,
            Body = preview.Body,
            CreatedByUserHash = caller.UserHash,
            CreatedAt = clock.GetUtcNow(),
        };
        db.ReminderDrafts.Add(draft);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // A concurrent call with the same idempotency key won the race: return its draft.
            db.ChangeTracker.Clear();
            var winner = await db.ReminderDrafts.SingleAsync(d => d.IdempotencyKey == key, cancellationToken);
            return Replay(winner, id);
        }

        return new ReminderResult(Created, draft.Id, false, preview, null, null,
            "Draft saved. It was not sent; a person sends it from the billing app.");
    }

    private static ReminderResult Replay(ReminderDraft draft, string requestedInvoiceId)
    {
        if (!string.Equals(draft.InvoiceId, requestedInvoiceId, StringComparison.Ordinal))
        {
            throw new ToolErrorException(ToolErrorCodes.Conflict,
                "This idempotency key was already used for a different invoice. Use a new key.");
        }

        return new ReminderResult(Created, draft.Id, true,
            new ReminderPreview(draft.InvoiceId, draft.To, draft.Subject, draft.Body), null, null,
            "This draft already existed for the idempotency key; nothing new was saved.");
    }

    private static ReminderPreview Compose(Invoice invoice)
    {
        var amount = (invoice.AmountCents / 100m).ToString("N2", CultureInfo.InvariantCulture);
        var due = invoice.DueOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var name = invoice.Customer?.Name ?? "customer";
        return new ReminderPreview(
            invoice.Id,
            invoice.Customer?.Email ?? "",
            $"Reminder: invoice {invoice.Number} was due on {due}",
            $"Hello {name},\n\nThis is a friendly reminder that invoice {invoice.Number} for {amount} {invoice.Currency} was due on {due}. " +
            "If you have already paid, please disregard this message.\n\nThank you,\nAccounts Receivable");
    }

    private static string Fingerprint(ReminderPreview preview) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(preview.To + "\n" + preview.Subject + "\n" + preview.Body)));

    private static string DraftId(string tenantId, string key) =>
        "rmd_" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(tenantId + "|" + key)))[..16];
}
