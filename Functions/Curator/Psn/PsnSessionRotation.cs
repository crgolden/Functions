namespace Functions.Curator.Psn;

using System.Diagnostics;
using System.Runtime.ExceptionServices;

public sealed class PsnSessionRotation
{
    private const string SessionRotatedEvent = "curator.psn.session-rotated";
    private const string AccountIndexTagName = "account.index";
    private const string AccountCountTagName = "account.count";

    private readonly IReadOnlyList<PsnSession> _sessions;
    private readonly Telemetry _telemetry;

    private int _index;

    public PsnSessionRotation(IReadOnlyList<PsnSession> sessions, Telemetry telemetry)
    {
        _sessions = sessions;
        _telemetry = telemetry;
    }

    public int Count => _sessions.Count;

    public bool HasSessions => _sessions.Count > 0;

    public async Task<T> RunAsync<T>(Func<PsnSession, Task<T>> operation)
    {
        if (!HasSessions)
        {
            throw new InvalidOperationException("No PSN session is configured; check HasSessions before running.");
        }

        ExceptionDispatchInfo? lastRejection = null;
        for (var attempt = 0; attempt < _sessions.Count; attempt++)
        {
            var rejectedIndex = _index;
            try
            {
                return await operation(_sessions[_index]).ConfigureAwait(false);
            }
            catch (PsnAuthException error)
            {
                lastRejection = ExceptionDispatchInfo.Capture(error);
                _telemetry.PsnSessionRotated();
                Telemetry.Tracing.RecordHandledException(SessionRotatedEvent, error, new ActivityTagsCollection
                {
                    { AccountIndexTagName, rejectedIndex },
                    { AccountCountTagName, _sessions.Count },
                });
                _index = (_index + 1) % _sessions.Count;
            }
        }

        lastRejection?.Throw();
        throw new PsnAuthException("Every configured PSN account rejected the request.");
    }
}
