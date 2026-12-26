using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace FieldDesk.Api.Features.Evals;

/// <summary>Leaves time between model requests, and remembers how long it waited.</summary>
/// <param name="stop">Ctrl+C. The agent has no token for it, so it is passed in here.</param>
public sealed class ThrottledChatClient(IChatClient inner, TimeSpan interval, CancellationToken stop)
    : DelegatingChatClient(inner)
{
    private long? _lastStart;

    public TimeSpan Waited { get; private set; }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stop);
        if (_lastStart is { } last && interval - Stopwatch.GetElapsedTime(last) is { Ticks: > 0 } delay)
        {
            var start = Stopwatch.GetTimestamp();
            await Task.Delay(delay, both.Token);
            Waited += Stopwatch.GetElapsedTime(start);
        }

        _lastStart = Stopwatch.GetTimestamp();
        return await base.GetResponseAsync(messages, options, both.Token);
    }
}
