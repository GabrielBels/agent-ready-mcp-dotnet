using System.Text.Json;
using ModelContextProtocol.Protocol;

namespace AcmeBilling.McpServer.Guardrails;

public static class ToolErrorCodes
{
    public const string InvalidArgument = "invalid_argument";
    public const string NotFound = "not_found";
    public const string Forbidden = "forbidden";
    public const string Conflict = "conflict";
    public const string PreconditionFailed = "precondition_failed";
    public const string ConfirmationInvalid = "confirmation_invalid";
    public const string Timeout = "timeout";
    public const string Unavailable = "unavailable";
}

/// <summary>An expected, explicit failure of a tool. The message is safe to show to the model.</summary>
public sealed class ToolErrorException : Exception
{
    public ToolErrorException(string code, string message)
        : base(message) => Code = code;

    public ToolErrorException()
        : this(ToolErrorCodes.Unavailable, "The tool failed.")
    {
    }

    public ToolErrorException(string message)
        : this(ToolErrorCodes.Unavailable, message)
    {
    }

    public ToolErrorException(string message, Exception innerException)
        : base(message, innerException) => Code = ToolErrorCodes.Unavailable;

    public string Code { get; }
}

public static class ToolResults
{
    public static CallToolResult Error(string code, string message, string correlationId) => new()
    {
        IsError = true,
        Content =
        [
            new TextContentBlock
            {
                Text = JsonSerializer.Serialize(new { error = code, message, correlationId }, JsonSerializerOptions.Web),
            },
        ],
    };

    public static int TextLength(CallToolResult result) =>
        result.Content.OfType<TextContentBlock>().Sum(c => c.Text.Length);
}
