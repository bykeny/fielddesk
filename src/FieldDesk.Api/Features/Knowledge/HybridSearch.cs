using System.ComponentModel.DataAnnotations.Schema;
using FieldDesk.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Pgvector;

namespace FieldDesk.Api.Features.Knowledge;

/// <summary>The score only reflects the rank. It says nothing about how relevant the section is.</summary>
public record SearchResult(
    [property: Column("chunk_id")] int ChunkId,
    [property: Column("source_key")] string SourceKey,
    [property: Column("heading")] string Heading,
    [property: Column("content")] string Content,
    [property: Column("exact_match")] bool ExactMatch,
    [property: Column("score")] double Score,
    [property: Column("distance")] double Distance);

/// <summary>Finds manual sections by combining exact error codes, full-text search and vector similarity.</summary>
public class HybridSearch(FieldDeskDbContext db, IEmbeddingGenerator<string, Embedding<float>> generator)
{
    /// <summary>
    /// docs/hybrid-search.sql with {0} to {3} in place of $1 to $4. EF Core sends each one as a parameter.
    /// A test compares the two, so change the document first.
    /// </summary>
    public const string Sql =
        """
        WITH params AS (
            SELECT {0}::text AS q, {1}::vector AS qv, {2}::text[] AS codes, {3}::int AS model_id,
                   replace(plainto_tsquery('english', {0})::text, '&', '|')::tsquery AS tsq
        ),
        exact AS (
            SELECT c.id, row_number() OVER (ORDER BY c.embedding <=> p.qv, c.id) AS rnk
            FROM manual_chunks c, params p
            WHERE c.device_model_id = p.model_id AND c.error_codes && p.codes
            ORDER BY rnk LIMIT 20
        ),
        fts AS (
            SELECT c.id, row_number() OVER (ORDER BY ts_rank_cd(c.search_vector, p.tsq) DESC, c.id) AS rnk
            FROM manual_chunks c, params p
            WHERE c.device_model_id = p.model_id AND c.search_vector @@ p.tsq
            ORDER BY rnk LIMIT 20
        ),
        vec AS (
            SELECT c.id, row_number() OVER (ORDER BY c.embedding <=> p.qv, c.id) AS rnk
            FROM manual_chunks c, params p
            WHERE c.device_model_id = p.model_id
            ORDER BY rnk LIMIT 20
        ),
        fused AS (
            SELECT id, sum(w / (60 + rnk)) AS score, bool_or(is_exact) AS exact_match
            FROM (
                SELECT id, rnk, 3.0 AS w, true AS is_exact FROM exact
                UNION ALL SELECT id, rnk, 1.0, false FROM fts
                UNION ALL SELECT id, rnk, 1.0, false FROM vec
            ) r
            GROUP BY id
        )
        SELECT c.id AS chunk_id, c.source_key, c.heading, c.content, f.exact_match,
               f.score::float8 AS score, (c.embedding <=> p.qv)::float8 AS distance
        FROM fused f JOIN manual_chunks c ON c.id = f.id CROSS JOIN params p
        ORDER BY f.score DESC, c.id
        LIMIT 5
        """;

    /// <summary>Returns up to 5 sections of the given device model, best first.</summary>
    public async Task<List<SearchResult>> SearchAsync(
        string queryText, int deviceModelId, CancellationToken cancellationToken)
    {
        var embeddings = await generator.GenerateAsync(
            [EmbeddingText.ForQuery(queryText)], cancellationToken: cancellationToken);

        // No LINQ after this: EF Core would wrap the SQL in a subquery, which does not have to keep its order.
        return await db.Database
            .SqlQueryRaw<SearchResult>(
                Sql, queryText, new Vector(embeddings[0].Vector), ErrorCodes.Find(queryText), deviceModelId)
            .ToListAsync(cancellationToken);
    }
}
