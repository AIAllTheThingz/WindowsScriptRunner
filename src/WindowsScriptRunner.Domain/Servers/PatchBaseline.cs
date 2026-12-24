using WindowsScriptRunner.Domain.Exceptions;

namespace WindowsScriptRunner.Domain.Servers;

/// <summary>The lowest acceptable update revision of one Windows build, and the day that update was released.</summary>
public sealed class PatchBaseline
{
    /// <summary>The highest build or revision accepted from a server.</summary>
    public const int MaximumNumber = 999_999;

    private static readonly DateOnly EarliestReleaseDate = new(2000, 1, 1);

    public PatchBaseline(int build, int revision, DateOnly releaseDate, DateTimeOffset updatedUtc)
    {
        if (build is < 1 or > MaximumNumber)
        {
            throw new DomainValidationException($"Build must be a number from 1 to {MaximumNumber}.");
        }

        Build = build;
        SetRevision(revision, releaseDate, updatedUtc);
    }

    public int Build { get; }
    public int Revision { get; private set; }
    public DateOnly ReleaseDate { get; private set; }
    public DateTimeOffset UpdatedUtc { get; private set; }

    /// <summary>Returns false, and changes nothing, when every value already matches.</summary>
    public bool Update(int revision, DateOnly releaseDate, DateTimeOffset updatedUtc)
    {
        if (revision == Revision && releaseDate == ReleaseDate)
        {
            return false;
        }

        SetRevision(revision, releaseDate, updatedUtc);
        return true;
    }

    private void SetRevision(int revision, DateOnly releaseDate, DateTimeOffset updatedUtc)
    {
        if (revision is < 0 or > MaximumNumber)
        {
            throw new DomainValidationException($"Revision must be a number from 0 to {MaximumNumber}.");
        }

        if (releaseDate < EarliestReleaseDate || releaseDate > DateOnly.FromDateTime(updatedUtc.UtcDateTime))
        {
            throw new DomainValidationException("Release date must be a day from 2000-01-01 to today (UTC).");
        }

        Revision = revision;
        ReleaseDate = releaseDate;
        UpdatedUtc = updatedUtc;
    }
}
