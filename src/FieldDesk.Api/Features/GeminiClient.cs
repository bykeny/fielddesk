using Google.GenAI;
using Google.GenAI.Types;

namespace FieldDesk.Api.Features;

/// <summary>The one place that creates a Gemini client, so every request has the same timeout and retries.</summary>
public static class GeminiClient
{
    public const string RateLimitReached = "Gemini's rate limit was reached and waiting did not help.";

    /// <summary>Returns null without a key.</summary>
    /// <param name="baseUrl">Only for tests, which use a local server instead of Gemini.</param>
    public static Client? Create(string? apiKey, string? baseUrl = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null;
        }

        // By default the SDK does not retry and has no timeout, so a stalled request would hang forever.
        var http = new HttpOptions
        {
            BaseUrl = baseUrl,
            // Milliseconds, for each attempt.
            Timeout = 30_000,
            // Waits of about 10, 20 and 40 seconds outlast a per-minute limit.
            RetryOptions = new HttpRetryOptions { Attempts = 4, InitialDelay = 10 }
        };
        // vertexAI is set here, because otherwise an environment variable could switch it on.
        return new Client(vertexAI: false, apiKey: apiKey, httpOptions: http);
    }

    /// <summary>A short reason for the user, or null if the error did not come from a request to Gemini.</summary>
    public static string? DescribeFailure(Exception exception) => exception switch
    {
        // ApiException, the SDK's error type, is an HttpRequestException too. A timeout is an OperationCanceledException.
        ApiException { StatusCode: 429 } => RateLimitReached,
        OperationCanceledException => "Gemini did not answer in time.",
        HttpRequestException => $"The request to Gemini failed: {exception.Message}",
        _ => null
    };

    /// <summary>
    /// Only the API and the agent eval may call Gemini through the shared services. "seed" and the retrieval eval stay
    /// cache-only, even if a key is configured, and "embeddings" creates its own client.
    /// </summary>
    public static bool IsAllowedFor(string[] args) =>
        args is ["eval", "--suite", "smoke", ..] or not ["seed" or "eval" or "embeddings", ..];
}
