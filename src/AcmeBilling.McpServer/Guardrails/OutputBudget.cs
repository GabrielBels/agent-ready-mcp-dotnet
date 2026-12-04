using System.Text.Json;

namespace AcmeBilling.McpServer.Guardrails;

public sealed record Budgeted<T>(IReadOnlyList<T> Items, bool Truncated, string? Notice);

/// <summary>
/// Caps a result by rows and by characters (AR-TOOL-02). When it cuts, it says so in the result,
/// so the model never mistakes a partial list for the whole.
/// </summary>
public static class OutputBudget
{
    /// <param name="candidates">Rows read from the store; read one more than <paramref name="maxRows"/> to detect that more exist.</param>
    public static Budgeted<T> Apply<T>(IReadOnlyList<T> candidates, int maxRows, int maxChars)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var included = new List<T>(Math.Min(candidates.Count, maxRows));
        var used = 0;

        foreach (var item in candidates)
        {
            if (included.Count == maxRows)
            {
                return new Budgeted<T>(included, true,
                    $"More rows match than the limit of {maxRows}. Narrow the filter to see the rest.");
            }

            var size = JsonSerializer.Serialize(item, JsonSerializerOptions.Web).Length;
            if (used + size > maxChars)
            {
                return new Budgeted<T>(included, true,
                    $"Result cut at the {maxChars}-character output budget after {included.Count} rows. Narrow the filter or lower the limit.");
            }

            included.Add(item);
            used += size;
        }

        return new Budgeted<T>(included, false, null);
    }
}
