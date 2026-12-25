WITH params AS (
    SELECT $1::text AS q, $2::vector AS qv, $3::text[] AS codes, $4::int AS model_id,
           replace(plainto_tsquery('english', $1)::text, '&', '|')::tsquery AS tsq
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
