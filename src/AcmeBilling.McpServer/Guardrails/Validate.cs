using System.Text.RegularExpressions;

namespace AcmeBilling.McpServer.Guardrails;

/// <summary>Input validation at the tool boundary. Every failure is an explicit "invalid_argument".</summary>
public static partial class Validate
{
    public static string Id(string? value, string prefix, string name)
    {
        if (value is null || !IdPattern().IsMatch(value) || !value.StartsWith(prefix + "_", StringComparison.Ordinal))
        {
            throw Invalid(name, $"must look like '{prefix}_...' (lowercase letters, digits and '_', up to 48 characters).");
        }

        return value;
    }

    public static string SearchText(string? value, string name)
    {
        var trimmed = value?.Trim() ?? "";
        if (trimmed.Length is < 2 or > 100 || trimmed.Any(char.IsControl))
        {
            throw Invalid(name, "must be 2 to 100 printable characters.");
        }

        return trimmed;
    }

    public static string IdempotencyKey(string? value, string name)
    {
        if (value is null || !IdempotencyKeyPattern().IsMatch(value))
        {
            throw Invalid(name, "must be 8 to 64 characters of letters, digits, '-' or '_'.");
        }

        return value;
    }

    public static int Range(int value, int min, int max, string name)
    {
        if (value < min || value > max)
        {
            throw Invalid(name, $"must be between {min} and {max}.");
        }

        return value;
    }

    private static ToolErrorException Invalid(string name, string rule) =>
        new(ToolErrorCodes.InvalidArgument, $"Argument '{name}' {rule}");

    [GeneratedRegex("^[a-z]{2,8}_[a-z0-9_]{1,40}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z0-9_-]{8,64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex IdempotencyKeyPattern();
}
