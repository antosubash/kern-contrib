using Kern.Verify;

namespace Kern.Contrib.Admin;

/// <summary>
/// Redacts secrets, credentials, tokens, hashes, and overly long diagnostic strings before
/// data reaches admin HTML or JSON responses (Rule 14).
/// </summary>
public static partial class KernAdminRedactor
{
    public const int MaxMessageLength = 240;

    public static string RedactDiagnostic(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        string redacted = VerifySecretRedactor.RedactText(value);
        redacted = KeyValueSecretRegex().Replace(redacted, "$1[REDACTED]");
        redacted = KernTokenPrefixRegex().Replace(redacted, "$1[REDACTED]");
        redacted = SessionKeyRegex().Replace(redacted, "$1[REDACTED]");
        redacted = LongHexOrBase64Regex().Replace(redacted, "[REDACTED]");

        if (redacted.Length > MaxMessageLength)
        {
            return string.Concat(redacted.AsSpan(0, MaxMessageLength), "…");
        }

        return redacted;
    }

    [System.Text.RegularExpressions.GeneratedRegex(
        @"(?i)((?:access[-_]?key|secret[-_]?key|api[-_]?key|client[-_]?secret|session[-_]?key|session[-_]?hash|data[-_]?protection[-_]?key|csrf[-_]?token|token)\s*[:=]\s*)([^;""'\s,}]+)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex KeyValueSecretRegex();

    [System.Text.RegularExpressions.GeneratedRegex(
        @"(kern_(?:pat|ev|pr)_)[A-Za-z0-9\-_]+",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex KernTokenPrefixRegex();

    [System.Text.RegularExpressions.GeneratedRegex(
        @"(?i)((?:Cookie|Set-Cookie|Authorization|X-API-Key)\s*:\s*)([^\r\n]+)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex SessionKeyRegex();

    [System.Text.RegularExpressions.GeneratedRegex(
        @"\b[A-Fa-f0-9]{48,}\b",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex LongHexOrBase64Regex();
}
