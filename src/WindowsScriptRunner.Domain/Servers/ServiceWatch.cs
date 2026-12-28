using WindowsScriptRunner.Domain.Exceptions;
using WindowsScriptRunner.Domain.Identifiers;
using WindowsScriptRunner.Domain.ValueObjects;

namespace WindowsScriptRunner.Domain.Servers;

/// <summary>
/// The one rule that watches the dummy service on one server for a second server, and what the last checks found.
/// Until the second part of ADR 0011 is built, a start is only recorded.
/// </summary>
public sealed class ServiceWatch
{
    /// <summary>
    /// Fixed here, in the WindowsScriptRunner.ServiceWatch module and in the two scripts that install the service and
    /// the endpoint. It never comes from a form, a setting or the database.
    /// </summary>
    public const string ServiceName = "WsrDummy";

    private static readonly TimeSpan MaximumAnswerAge = TimeSpan.FromMinutes(10);

    public ServiceWatch(
        ManagedServerId watchedServerId,
        ManagedServerId secondServerId,
        UserIdentity savedBy,
        DateTimeOffset updatedUtc)
    {
        WatchedServerId = watchedServerId ?? throw new DomainValidationException("The watched server is required.");
        SecondServerId = secondServerId ?? throw new DomainValidationException("The second server is required.");
        SavedBy = savedBy ?? throw new DomainValidationException("The person who saves the rule is required.");
        UpdatedUtc = updatedUtc;
        if (watchedServerId == secondServerId)
        {
            throw new DomainValidationException("The watched server and the second server must be different.");
        }
    }

    public ManagedServerId WatchedServerId { get; }
    public ManagedServerId SecondServerId { get; }
    public UserIdentity SavedBy { get; }

    /// <summary>When the rule was saved. A check does not change it, so an open form stays valid.</summary>
    public DateTimeOffset UpdatedUtc { get; }

    public DateTimeOffset? LastCheckUtc { get; private set; }
    public ServiceWatchResult? LastResult { get; private set; }

    /// <summary>When the server last said for certain that the service was running or stopped.</summary>
    public DateTimeOffset? LastAnsweredUtc { get; private set; }

    /// <summary>
    /// Identifies the last start that was seen. It comes from the watched server's clock, so it is only compared for
    /// equality.
    /// </summary>
    public DateTimeOffset? LastProcessCreatedUtc { get; private set; }

    public DateTimeOffset? LastStartSeenUtc { get; private set; }
    public ServiceStartDecision? LastStartDecision { get; private set; }

    internal static ServiceWatch Rehydrate(
        ManagedServerId watchedServerId,
        ManagedServerId secondServerId,
        UserIdentity savedBy,
        DateTimeOffset updatedUtc,
        DateTimeOffset? lastCheckUtc,
        ServiceWatchResult? lastResult,
        DateTimeOffset? lastAnsweredUtc,
        DateTimeOffset? lastProcessCreatedUtc,
        DateTimeOffset? lastStartSeenUtc,
        ServiceStartDecision? lastStartDecision) =>
        new(watchedServerId, secondServerId, savedBy, updatedUtc)
        {
            LastCheckUtc = lastCheckUtc,
            LastResult = lastResult,
            LastAnsweredUtc = lastAnsweredUtc,
            LastProcessCreatedUtc = lastProcessCreatedUtc,
            LastStartSeenUtc = lastStartSeenUtc,
            LastStartDecision = lastStartDecision,
        };

    /// <summary>
    /// Records one check, which began at <paramref name="checkedUtc"/>. Returns what was decided about a new start, or
    /// null when there was none.
    /// </summary>
    public ServiceStartDecision? RecordCheck(
        DateTimeOffset checkedUtc,
        ServiceWatchResult result,
        DateTimeOffset? processCreatedUtc = null)
    {
        if (result == ServiceWatchResult.Running != processCreatedUtc.HasValue)
        {
            throw new DomainValidationException("Only a running service has a process creation time.");
        }

        LastCheckUtc = checkedUtc;
        LastResult = result;
        if (result is not (ServiceWatchResult.Running or ServiceWatchResult.Stopped))
        {
            return null;
        }

        ServiceStartDecision? decision = null;
        if (processCreatedUtc is not null && processCreatedUtc != LastProcessCreatedUtc)
        {
            LastProcessCreatedUtc = processCreatedUtc;
            // Without an earlier answer this is only the starting point: nobody knows when the service was started.
            if (LastAnsweredUtc is { } answeredUtc)
            {
                // A negative age means that SQL Server's clock was set back, so nobody knows the real one. A smaller
                // step back during an outage cannot be seen here.
                decision = checkedUtc < answeredUtc || checkedUtc - answeredUtc > MaximumAnswerAge
                    ? ServiceStartDecision.TooLate
                    : ServiceStartDecision.OnlyWatched;
                LastStartSeenUtc = checkedUtc;
                LastStartDecision = decision;
            }
        }

        LastAnsweredUtc = checkedUtc;
        return decision;
    }
}
