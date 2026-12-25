using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FieldDesk.Api.Features.Knowledge;

/// <summary>One section of a manual. The content does not repeat the heading.</summary>
public record ManualSection(int Ordinal, string SourceKey, string Heading, string Content, string[] ErrorCodes);

/// <summary>Splits a manual at every ## and ### heading.</summary>
public static partial class ManualChunker
{
    /// <summary>Increase this when the chunking rules change, so that seeding replaces the stored chunks.</summary>
    private const int Version = 1;

    public static List<ManualSection> Split(ManualEntry entry, string text)
    {
        text = NormalizeLineEndings(text);
        var headings = HeadingPattern().Matches(text);
        var sections = new List<ManualSection>();

        // Starting at the first heading also skips the text before it.
        for (var i = 0; i < headings.Count; i++)
        {
            var start = headings[i].Index + headings[i].Length;
            var end = i + 1 < headings.Count ? headings[i + 1].Index : text.Length;
            var content = text[start..end].Trim();
            if (content.Length == 0)
            {
                continue;
            }

            var heading = headings[i].Groups[1].Value;
            sections.Add(new ManualSection(
                sections.Count + 1,
                $"{entry.DeviceModel.ToLowerInvariant()}/{entry.Slug}#{Slugify(heading)}",
                heading,
                content,
                // Heading only: the LED table mentions many codes and would match too often.
                ErrorCodes.Find(heading)));
        }

        return sections;
    }

    /// <summary>Covers everything that decides which rows a manual produces. A new hash means the rows are outdated.</summary>
    public static string ComputeContentHash(
        ManualEntry entry, string text, string embeddingModel, int embeddingDimensions)
    {
        var input = string.Join('\n',
            Version, embeddingModel, embeddingDimensions,
            entry.DeviceModel, entry.Kind, entry.Slug, entry.Title,
            NormalizeLineEndings(text));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    // Git can check files out with CRLF on Windows. Both systems must give the same chunks and hashes.
    private static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n");

    private static string Slugify(string heading) =>
        NonSlugPattern().Replace(heading.ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex(@"^#{2,3}[ \t]+(\S.*?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex HeadingPattern();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlugPattern();
}
