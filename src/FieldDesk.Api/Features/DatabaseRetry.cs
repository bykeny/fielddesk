using Npgsql;

namespace FieldDesk.Api.Features;

/// <summary>Repeats a save that must not get lost because of a short database problem.</summary>
public static class DatabaseRetry
{
    // Together 7 seconds, which outlasts a short database restart. After that, startup recovery takes over.
    private static readonly TimeSpan[] Delays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4)];

    /// <summary>
    /// The save must be safe to repeat. A failed attempt may have been committed, with only the answer lost.
    /// </summary>
    public static async Task RunAsync(Func<Task> save)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await save();
                return;
            }
            catch (Exception exception) when (IsDatabaseError(exception) && attempt < Delays.Length)
            {
                await Task.Delay(Delays[attempt]);
            }
        }
    }

    /// <summary>EF Core can wrap connection errors in another exception.</summary>
    public static bool IsDatabaseError(Exception exception) =>
        exception is NpgsqlException or { InnerException: NpgsqlException };
}
