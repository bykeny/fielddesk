using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Seeding;

namespace FieldDesk.Api.Features.Knowledge;

/// <summary>One entry in seed/manuals/manuals.json. The file is relative to the manifest.</summary>
public record ManualEntry(string File, string DeviceModel, ManualKind Kind, string Slug, string Title);

public record LoadedManual(ManualEntry Entry, string Text, List<ManualSection> Sections);

/// <summary>Reads the manifest and splits every manual it lists.</summary>
public static class ManualLibrary
{
    public static async Task<List<LoadedManual>> LoadAsync(string manifestPath, CancellationToken cancellationToken)
    {
        var entries = await SeedData.ReadAsync<List<ManualEntry>>(manifestPath, cancellationToken);
        // The file identifies a manual in the database, so it can only be listed once.
        var repeated = entries.GroupBy(e => e.File).FirstOrDefault(g => g.Count() > 1);
        if (repeated is not null)
        {
            throw new SeedException($"Manual '{repeated.Key}' is listed more than once in {manifestPath}.");
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;

        var manuals = new List<LoadedManual>();
        foreach (var entry in entries)
        {
            var path = Path.Combine(folder, entry.File);
            if (!File.Exists(path))
            {
                throw new SeedException($"Manual not found: {path}");
            }

            var text = await File.ReadAllTextAsync(path, cancellationToken);
            manuals.Add(new LoadedManual(entry, text, ManualChunker.Split(entry, text)));
        }

        // Checked across all manuals, because two of them can share a device model and slug.
        var duplicate = manuals.SelectMany(m => m.Sections).GroupBy(s => s.SourceKey).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            var headings = string.Join(", ", duplicate.Select(s => $"\"{s.Heading}\""));
            throw new SeedException($"Source key '{duplicate.Key}' is used by more than one section: {headings}.");
        }

        return manuals;
    }
}
