using FieldDesk.Api.Data;
using FieldDesk.Api.Features.Knowledge;
using FieldDesk.Api.Features.Seeding;

namespace FieldDesk.Tests;

public class ManualChunkerTests
{
    private static readonly string ManifestPath = Path.Combine(AppContext.BaseDirectory, "manuals", "manuals.json");

    private static readonly ManualEntry Entry = new("x.md", "Model-A", ManualKind.Manual, "manual", "Title");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Our_manual_gives_16_chunks_with_unique_keys()
    {
        var sections = (await LoadManualAsync()).Sections;

        Assert.Equal(16, sections.Count);
        Assert.Equal(16, sections.Select(s => s.SourceKey).Distinct().Count());
        Assert.Equal(Enumerable.Range(1, 16), sections.Select(s => s.Ordinal));
    }

    [Fact]
    public async Task Headings_without_their_own_text_give_no_chunk()
    {
        var headings = (await LoadManualAsync()).Sections.Select(s => s.Heading).ToList();

        Assert.DoesNotContain("Error codes", headings);
        Assert.DoesNotContain("Firmware notes", headings);
        // The sections below those headings are still there.
        Assert.Contains("E-101: Low supply voltage", headings);
        Assert.Contains("Firmware 3.2.0 (current version)", headings);
    }

    [Fact]
    public async Task Error_codes_come_from_the_heading_only()
    {
        var sections = (await LoadManualAsync()).Sections;

        var sim = Assert.Single(sections, s => s.SourceKey == "trackpro-x2/manual#e-204-sim-not-detected");
        Assert.Equal(["E-204"], sim.ErrorCodes);

        var leds = Assert.Single(sections, s => s.Heading == "Status LEDs");
        Assert.Contains("E-204", leds.Content);
        Assert.Empty(leds.ErrorCodes);
    }

    [Fact]
    public async Task Crlf_and_lf_give_identical_chunks_and_hashes()
    {
        var manual = await LoadManualAsync();
        var lf = manual.Text.Replace("\r\n", "\n");
        var crlf = lf.Replace("\n", "\r\n");
        Assert.NotEqual(lf, crlf);

        Assert.Equivalent(ManualChunker.Split(manual.Entry, lf), ManualChunker.Split(manual.Entry, crlf), strict: true);
        Assert.Equal(
            ManualChunker.ComputeContentHash(manual.Entry, lf, "model", 1536),
            ManualChunker.ComputeContentHash(manual.Entry, crlf, "model", 1536));
    }

    [Fact]
    public void A_chunk_ends_at_the_next_heading_and_text_before_the_first_one_is_ignored()
    {
        var sections = ManualChunker.Split(
            Entry, "# Title\n\nIntro\n\n## One\n\nFirst\n\n#### Detail\n\nMore\n\n### Two (b)\n\nSecond\n");

        Assert.Equal(
            [("model-a/manual#one", "First\n\n#### Detail\n\nMore"), ("model-a/manual#two-b", "Second")],
            sections.Select(s => (s.SourceKey, s.Content)));
    }

    [Fact]
    public async Task Two_sections_with_the_same_source_key_fail_clearly()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var manifestPath = Path.Combine(folder.FullName, "manuals.json");
            await File.WriteAllTextAsync(
                manifestPath,
                """[{"file":"a.md","device_model":"Model-A","kind":"Manual","slug":"manual","title":"A"}]""",
                Cancel);
            await File.WriteAllTextAsync(
                Path.Combine(folder.FullName, "a.md"), "## Sleep mode\n\nOne\n\n## Sleep-mode\n\nTwo\n", Cancel);

            var exception = await Assert.ThrowsAsync<SeedException>(() => ManualLibrary.LoadAsync(manifestPath, Cancel));

            Assert.Contains("model-a/manual#sleep-mode", exception.Message);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static async Task<LoadedManual> LoadManualAsync() =>
        Assert.Single(await ManualLibrary.LoadAsync(ManifestPath, Cancel));
}
