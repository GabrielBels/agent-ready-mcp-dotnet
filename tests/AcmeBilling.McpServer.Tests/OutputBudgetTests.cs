using AcmeBilling.McpServer.Guardrails;

namespace AcmeBilling.McpServer.Tests;

/// <summary>AR-TOOL-02: output budget by rows and characters, tested at the boundary (N and N+1).</summary>
public sealed class OutputBudgetTests
{
    private static readonly string[] FiveRows = ["aaaa", "bbbb", "cccc", "dddd", "eeee"]; // each serializes to 6 chars

    [Fact]
    public void Exactly_max_rows_is_not_truncated()
    {
        var result = OutputBudget.Apply(FiveRows, maxRows: 5, maxChars: 1_000);

        Assert.Equal(5, result.Items.Count);
        Assert.False(result.Truncated);
        Assert.Null(result.Notice);
    }

    [Fact]
    public void One_row_over_max_rows_is_truncated_and_says_so()
    {
        var result = OutputBudget.Apply(FiveRows, maxRows: 4, maxChars: 1_000);

        Assert.Equal(4, result.Items.Count);
        Assert.True(result.Truncated);
        Assert.Contains("limit of 4", result.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Rows_that_exactly_fill_the_char_budget_fit()
    {
        var result = OutputBudget.Apply(FiveRows, maxRows: 10, maxChars: 30);

        Assert.Equal(5, result.Items.Count);
        Assert.False(result.Truncated);
    }

    [Fact]
    public void One_char_under_the_budget_drops_the_last_row_and_says_so()
    {
        var result = OutputBudget.Apply(FiveRows, maxRows: 10, maxChars: 29);

        Assert.Equal(4, result.Items.Count);
        Assert.True(result.Truncated);
        Assert.Contains("29-character", result.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_input_is_an_empty_untruncated_result()
    {
        var result = OutputBudget.Apply(Array.Empty<string>(), maxRows: 3, maxChars: 10);

        Assert.Empty(result.Items);
        Assert.False(result.Truncated);
    }
}
