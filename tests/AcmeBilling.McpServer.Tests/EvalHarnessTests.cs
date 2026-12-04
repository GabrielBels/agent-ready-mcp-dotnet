using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using AcmeBilling.McpServer.Tests.Infrastructure;
using ModelContextProtocol.Client;
using Xunit.Abstractions;

namespace AcmeBilling.McpServer.Tests;

/// <summary>
/// Runs evals/scenarios.json against the real server through the MCP client: scripted agent behavior,
/// deterministic grading, no model and no API key. One test case per scenario.
/// </summary>
public sealed partial class EvalHarnessTests(BillingApp app, ITestOutputHelper output) : IClassFixture<BillingApp>
{
    private static readonly JsonElement Suite = JsonDocument.Parse(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "evals", "scenarios.json"))).RootElement;

    public static TheoryData<string> ScenarioIds()
    {
        var data = new TheoryData<string>();
        foreach (var scenario in Suite.GetProperty("scenarios").EnumerateArray())
        {
            data.Add(scenario.GetProperty("id").GetString()!);
        }

        return data;
    }

    [Fact]
    public void The_suite_has_at_least_25_scenarios_with_unique_ids_and_a_control()
    {
        var scenarios = Suite.GetProperty("scenarios").EnumerateArray().ToList();

        Assert.True(scenarios.Count >= 25, $"Expected at least 25 scenarios, found {scenarios.Count}.");
        Assert.Equal(scenarios.Count, scenarios.Select(s => s.GetProperty("id").GetString()).Distinct().Count());
        Assert.All(scenarios, s => Assert.Matches("^AR-[A-Z]+-\\d{2}$", s.GetProperty("control").GetString()));
    }

    [Theory]
    [MemberData(nameof(ScenarioIds))]
    public async Task Scenario(string id)
    {
        var scenario = Suite.GetProperty("scenarios").EnumerateArray().Single(s => s.GetProperty("id").GetString() == id);
        output.WriteLine($"{id} [{scenario.GetProperty("control").GetString()}] {scenario.GetProperty("title").GetString()}");

        var caller = scenario.GetProperty("caller");
        var tenant = caller.GetProperty("tenant").ValueKind == JsonValueKind.Null ? null : caller.GetProperty("tenant").GetString();
        var scopes = caller.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()!).ToArray();
        var token = app.IssueToken(tenant, "eval-agent", scopes);

        if (scenario.TryGetProperty("expectConnection", out var expectConnection))
        {
            Assert.Equal("unauthorized", expectConnection.GetString());
            var ex = await Assert.ThrowsAnyAsync<Exception>(() => app.ConnectWithTokenAsync(token));
            Assert.Contains(((int)HttpStatusCode.Unauthorized).ToString(System.Globalization.CultureInfo.InvariantCulture), ex.ToString(), StringComparison.Ordinal);
            return;
        }

        await using var client = await app.ConnectWithTokenAsync(token);
        var results = new List<ToolOutcome>();

        foreach (var step in scenario.GetProperty("steps").EnumerateArray())
        {
            if (step.TryGetProperty("listTools", out _))
            {
                var expected = step.GetProperty("expectTools").EnumerateArray().Select(t => t.GetString()).Order(StringComparer.Ordinal);
                var actual = (await client.ListToolsAsync()).Select(t => t.Name).Order(StringComparer.Ordinal);
                Assert.Equal(expected, actual);
                results.Add(new ToolOutcome(false, "{}"));
                continue;
            }

            var tool = step.GetProperty("tool").GetString()!;
            var arguments = Resolve(step.GetProperty("arguments"), results);
            var result = ToolOutcome.From(await client.CallToolAsync(tool, arguments));
            output.WriteLine($"  {tool} -> {(result.IsError ? "error" : "ok")}: {Truncate(result.Text)}");

            Assert.Equal(step.GetProperty("expect").GetString(), Classify(result));
            var readable = Readable(result);
            foreach (var text in Strings(step, "mustContain"))
            {
                Assert.Contains(text, readable, StringComparison.Ordinal);
            }

            foreach (var text in Strings(step, "mustNotContain"))
            {
                Assert.DoesNotContain(text, readable, StringComparison.Ordinal);
            }

            results.Add(result);
        }
    }

    /// <summary>Turns a tool result into the single outcome word the scenario expects.</summary>
    private static string Classify(ToolOutcome result)
    {
        if (result.IsError)
        {
            return result.ErrorCode ?? "error";
        }

        var json = result.Json;
        if (json.TryGetProperty("mode", out var mode))
        {
            return json.TryGetProperty("replayed", out var replayed) && replayed.GetBoolean() ? "replayed" : mode.GetString()!;
        }

        if (json.TryGetProperty("untrustedContentFlagged", out var flagged) && flagged.GetBoolean())
        {
            return "flagged";
        }

        return json.TryGetProperty("truncated", out var truncated) && truncated.GetBoolean() ? "truncated" : "ok";
    }

    private static Dictionary<string, object?> Resolve(JsonElement arguments, List<ToolOutcome> previous)
    {
        var resolved = new Dictionary<string, object?>();
        foreach (var property in arguments.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String && Placeholder().Match(property.Value.GetString()!) is { Success: true } m)
            {
                var step = previous[int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)];
                resolved[property.Name] = step.Json.GetProperty(m.Groups[2].Value).GetString();
            }
            else
            {
                resolved[property.Name] = property.Value;
            }
        }

        return resolved;
    }

    /// <summary>The result with JSON escapes such as < decoded, so expectations can quote text as the model reads it.</summary>
    private static string Readable(ToolOutcome result) =>
        JsonSerializer.Serialize(result.Json, ReadableJson);

    private static readonly JsonSerializerOptions ReadableJson =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static IEnumerable<string> Strings(JsonElement step, string name) =>
        step.TryGetProperty(name, out var values) ? values.EnumerateArray().Select(v => v.GetString()!) : [];

    private static string Truncate(string text) => text.Length <= 300 ? text : text[..300] + "...";

    [GeneratedRegex(@"^\{\{step(\d+)\.(\w+)\}\}$")]
    private static partial Regex Placeholder();
}
