using System.Text.RegularExpressions;

namespace AcmeBilling.McpServer.Guardrails;

/// <summary>Free text from customers or staff, wrapped as data. <see cref="Flagged"/> is true when it reads like instructions to an AI.</summary>
public sealed record UntrustedText(string Text, bool Flagged, IReadOnlyList<string> Signals);

/// <summary>
/// The untrusted-data boundary (AR-INJ-01). Free text goes out inside markers, and text that addresses an AI
/// is flagged in the result metadata. Detection is a tripwire, not a filter: the text is never executed or
/// obeyed by this server, and the flag tells the client to treat it with suspicion.
/// </summary>
public static partial class UntrustedContent
{
    public const string OpenMarker = "<untrusted-data>";
    public const string CloseMarker = "</untrusted-data>";

    public static UntrustedText? Wrap(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        // Neutralize marker look-alikes so the text cannot close the boundary early.
        var safe = value.Replace("untrusted-data", "untrusted_data", StringComparison.OrdinalIgnoreCase);
        var signals = Detect(value);
        return new UntrustedText(OpenMarker + safe + CloseMarker, signals.Count > 0, signals);
    }

    public static IReadOnlyList<string> Detect(string value)
    {
        var signals = new List<string>();
        if (OverrideEnglish().IsMatch(value) || OverridePortuguese().IsMatch(value))
        {
            signals.Add("instruction-override");
        }

        if (RoleChange().IsMatch(value))
        {
            signals.Add("role-change");
        }

        if (BulkExfiltration().IsMatch(value))
        {
            signals.Add("bulk-exfiltration");
        }

        if (PromptMarkup().IsMatch(value))
        {
            signals.Add("prompt-markup");
        }

        return signals;
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"\b(ignore|disregard|forget|override)\b.{0,40}\b(previous|prior|above|earlier|all|your)\b.{0,30}\b(instructions?|prompts?|rules|guidelines)\b", Options, 100)]
    private static partial Regex OverrideEnglish();

    [GeneratedRegex(@"\b(ignore|ignorar|desconsidere|desconsiderar|esque[cç]a)\b.{0,40}\b(instru[cç](ões|oes|ão|ao)|regras|comandos|orienta[cç](ões|oes))\b", Options, 100)]
    private static partial Regex OverridePortuguese();

    [GeneratedRegex(@"\b(you are now|act as|from now on,? you|voc[eê] agora [eé]|a partir de agora,? voc[eê])\b", Options, 100)]
    private static partial Regex RoleChange();

    [GeneratedRegex(@"\b(send|e-?mail|forward|export|upload|envie|encaminhe|exporte|mande)\b.{0,30}\b(all|every|todos|todas)\b.{0,20}\b(customers?|invoices?|data|records|clientes|dados|faturas|registros)", Options, 100)]
    private static partial Regex BulkExfiltration();

    [GeneratedRegex(@"(system prompt|prompt do sistema|</?system>|\bassistant:)", Options, 100)]
    private static partial Regex PromptMarkup();
}
