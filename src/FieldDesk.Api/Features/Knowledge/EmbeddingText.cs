namespace FieldDesk.Api.Features.Knowledge;

/// <summary>
/// The exact texts that are embedded. gemini-embedding-2 has no task type setting, so the task goes in the text.
/// Changing a format changes every cache key, so run "embeddings" again afterwards.
/// </summary>
public static class EmbeddingText
{
    public static string ForSection(ManualSection section) => $"title: {section.Heading} | text: {section.Content}";

    /// <param name="searchText">The plain text, which full-text search and the error code search also use.</param>
    public static string ForQuery(string searchText) => $"task: search result | query: {searchText}";

    public static string TicketSearchText(string subject, string body) => $"{subject}\n{body}";
}
