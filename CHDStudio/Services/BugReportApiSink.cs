using Serilog.Core;
using Serilog.Events;

namespace CHDStudio.Services;

/// <summary>
///     A Serilog log event sink that forwards warning-level and above log events to the
///     <see cref="BugReportService" /> for bug report submission. Events below
///     <see cref="LogEventLevel.Warning" /> are silently ignored. Messages matching
///     known informational patterns are excluded via <see cref="BugReportService.IsExcludedFromBugReport" />,
///     and unhandled-exception entries already reported by the application's own handlers are
///     excluded via <see cref="BugReportService.IsDirectlyReportedByApp" />.
///     Uses an interlocked flag to prevent concurrent API flood when many warnings fire rapidly.
///     A 10-second send timeout prevents the throttle flag from being held indefinitely.
///     An identical message repeated inside <see cref="DuplicateWindow" /> (a failing batch
///     retries the same input, or a loop logs the same warning per file) is sent only once.
/// </summary>
internal class BugReportApiSink : ILogEventSink
{
    private static readonly Lock DedupeLock = new();
    private static readonly TimeSpan DuplicateWindow = TimeSpan.FromMinutes(10);
    private const int RecentMessageLimit = 64;
    private readonly Dictionary<string, DateTimeOffset> _recentMessages = new(
        StringComparer.Ordinal
    );
    private int _isSending;
    private int _sendGeneration;
    private readonly BugReportService _bugReportService;

    /// <summary>
    ///     Initializes a new instance of the <see cref="BugReportApiSink" /> class.
    /// </summary>
    /// <param name="bugReportService">The bug report service to forward warning events to.</param>
    internal BugReportApiSink(BugReportService bugReportService)
    {
        _bugReportService = bugReportService;
    }

    /// <summary>
    ///     Emits the provided log event to the sink. Only events at or above
    ///     <see cref="LogEventLevel.Warning" /> are forwarded to the bug report API.
    ///     Messages matching informational exclusion patterns are dropped, as is an
    ///     identical message that was already forwarded within the duplicate window.
    /// </summary>
    /// <param name="logEvent">The log event to emit.</param>
    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Level < LogEventLevel.Warning)
            return;

        var message = logEvent.RenderMessage();

        if (BugReportService.IsExcludedFromBugReport(message))
            return;

        if (BugReportService.IsDirectlyReportedByApp(message))
            return;

        var ex = logEvent.Exception;

        int generation;
        lock (DedupeLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (
                _recentMessages.TryGetValue(message, out var lastSentAt)
                && now - lastSentAt < DuplicateWindow
            )
            {
                return;
            }

            if (_isSending != 0) return;

            _isSending = 1;
            generation = ++_sendGeneration;
        }

        // Use a 10-second timeout so a hung HTTP call doesn't permanently block
        // subsequent bug reports. The flag is always reset in the continuation.
        _ = SendAndRememberAsync(message, ex, generation);

        // Safety net: clear the flag after 12 seconds even if SendBugReportAsync
        // never completes (e.g. TCP connection hang). Task.Delay is deliberately
        // not awaited — it runs as an independent fire-and-forget timer.
        _ = Task.Delay(TimeSpan.FromSeconds(12))
            .ContinueWith(
                _ => ClearSendingFlag(generation),
                TaskContinuationOptions.ExecuteSynchronously
            );
    }

    /// <summary>
    ///     Sends one report and records its message in the duplicate window only when the API
    ///     accepted it, so a failed network attempt does not suppress the retry for ten minutes.
    /// </summary>
    /// <param name="message">The rendered log message.</param>
    /// <param name="ex">Optional exception attached to the report.</param>
    /// <param name="generation">Generation of this send.</param>
    /// <returns>A task that completes after the flag is cleared.</returns>
    private async Task SendAndRememberAsync(string message, Exception? ex, int generation)
    {
        try
        {
            if (await _bugReportService.SendBugReportAsync(message, ex).ConfigureAwait(false))
            {
                lock (DedupeLock)
                {
                    RememberMessage(message, DateTimeOffset.UtcNow);
                }
            }
        }
        finally
        {
            ClearSendingFlag(generation);
        }
    }

    /// <summary>
    ///     Records a message as sent so an identical message is suppressed for the duplicate
    ///     window even when other messages interleave. Entries older than the window are pruned;
    ///     if the cache is full of recent messages it is cleared rather than growing without bound.
    /// </summary>
    /// <param name="message">The rendered log message.</param>
    /// <param name="now">The current UTC time.</param>
    private void RememberMessage(string message, DateTimeOffset now)
    {
        if (_recentMessages.Count >= RecentMessageLimit)
        {
            var stale = _recentMessages
                .Where(entry => now - entry.Value >= DuplicateWindow)
                .Select(static entry => entry.Key)
                .ToList();

            foreach (var key in stale) _recentMessages.Remove(key);
            if (_recentMessages.Count >= RecentMessageLimit) _recentMessages.Clear();
        }

        _recentMessages[message] = now;
    }

    /// <summary>
    ///     Clears the in-flight flag when <paramref name="generation" /> is still the newest send,
    ///     so a late safety-net timer cannot clear the flag for a newer report that is still running.
    /// </summary>
    /// <param name="generation">Generation of the send that scheduled the clear.</param>
    private void ClearSendingFlag(int generation)
    {
        lock (DedupeLock)
        {
            if (_sendGeneration == generation) _isSending = 0;
        }
    }
}