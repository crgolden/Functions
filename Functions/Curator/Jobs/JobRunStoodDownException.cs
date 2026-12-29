namespace Functions.Curator.Jobs;

using System.Globalization;
using JetBrains.Annotations;

[PublicAPI]
public sealed class JobRunStoodDownException : Exception
{
    private const string StoodDownFormat = "Run {0} left the running state while the worker was still processing it.";

    private JobRunStoodDownException(string message, Guid runId)
        : base(message) => RunId = runId;

    public Guid RunId { get; }

    public static JobRunStoodDownException ForRun(Guid runId) =>
        new(string.Format(CultureInfo.InvariantCulture, StoodDownFormat, runId), runId);
}
