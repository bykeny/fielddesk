using System.Text.RegularExpressions;

namespace FieldDesk.Api.Features.Knowledge;

public static partial class ErrorCodes
{
    /// <summary>Finds codes such as "E-204", "e204" or "E204" and returns each one once, as "E-204".</summary>
    public static string[] Find(string text) =>
        CodePattern().Matches(text).Select(m => $"E-{m.Groups[1].Value}").Distinct().ToArray();

    [GeneratedRegex(@"\bE-?(\d{3})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
