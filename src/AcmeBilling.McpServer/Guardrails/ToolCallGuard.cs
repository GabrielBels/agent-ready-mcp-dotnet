using System.Security.Claims;
using System.Text.Json;
using AcmeBilling.McpServer.Auth;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;

namespace AcmeBilling.McpServer.Guardrails;

/// <summary>
/// Runs around every tool call: authorize (deny by default), enforce the timeout, turn every failure into an
/// explicit error with no partial data (AR-ERR-01), and write one audit line (AR-OBS-01).
/// </summary>
public sealed partial class ToolCallGuard(
    ToolPolicy policy,
    AuditLog audit,
    TimeProvider clock,
    IOptions<GuardrailOptions> options,
    ILogger<ToolCallGuard> logger)
{
    public async ValueTask<CallToolResult> InvokeAsync(
        ClaimsPrincipal? user,
        string? toolName,
        IDictionary<string, JsonElement>? arguments,
        Func<CancellationToken, ValueTask<CallToolResult>> next,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(next);
        var started = clock.GetTimestamp();
        var correlationId = Guid.NewGuid().ToString("N")[..12];
        var caller = CallerIdentity.From(user);
        var tool = toolName ?? "";

        CallToolResult result;
        string outcome;
        string? errorCode = null;

        var decision = policy.Evaluate(caller, tool);
        if (!decision.Allowed)
        {
            outcome = "denied";
            errorCode = ToolErrorCodes.Forbidden;
            result = ToolResults.Error(errorCode, decision.Reason, correlationId);
        }
        else
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(options.Value.ToolTimeout);
            try
            {
                result = await next(timeout.Token).ConfigureAwait(false);
                outcome = result.IsError == true ? "error" : "ok";
            }
            catch (ToolErrorException ex)
            {
                outcome = "rejected";
                errorCode = ex.Code;
                result = ToolResults.Error(ex.Code, ex.Message, correlationId);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                outcome = "timeout";
                errorCode = ToolErrorCodes.Timeout;
                result = ToolResults.Error(errorCode,
                    $"The tool did not finish within {options.Value.ToolTimeout.TotalSeconds:0.#} s. No partial data was returned.",
                    correlationId);
            }
#pragma warning disable CA1031 // Fail closed: any unexpected failure becomes an explicit error, never partial data.
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
            {
                outcome = "failed";
                errorCode = ToolErrorCodes.Unavailable;
                // Log the exception type only: messages from data providers can echo data.
                LogUnexpectedFailure(logger, tool, ex.GetType().Name, correlationId);
                result = ToolResults.Error(errorCode,
                    $"The billing service could not complete this request. No partial data was returned. Reference: {correlationId}.",
                    correlationId);
            }
        }

        audit.Record(new AuditEntry(
            correlationId,
            ToolCatalog.RequiredScope.ContainsKey(tool) ? tool : "(unknown)", // never log a caller-chosen string
            caller?.TenantId,
            caller?.UserHash,
            outcome,
            errorCode,
            AuditLog.HashArguments(arguments),
            ToolResults.TextLength(result),
            (long)clock.GetElapsedTime(started).TotalMilliseconds));

        return result;
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Error,
        Message = "Tool {Tool} failed with {ExceptionType}; correlationId={CorrelationId}")]
    private static partial void LogUnexpectedFailure(ILogger logger, string tool, string exceptionType, string correlationId);
}
