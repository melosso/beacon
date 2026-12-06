namespace Beacon.Core.Models;

public enum ConsentStatus
{
    OptedIn = 0,
    OptedOut = 1,
    PendingConfirmation = 2  // Awaiting double opt-in email confirmation
}

public enum ConsentSource
{
    Url = 0,
    Api = 1,
    Admin = 2,
    Erasure = 3,
    AdminLink = 4,
    OneClick = 5
}

/// <summary>API wire values for <see cref="ConsentStatus"/>: <c>opted_in</c> and <c>opted_out</c>.</summary>
public static class ConsentStatusWire
{
    public const string OptedIn = "opted_in";
    public const string OptedOut = "opted_out";

    /// <summary>Wire value of a stored status. Pending confirmation returns <c>opted_out</c>: no mail before confirmation.</summary>
    public static string ToWire(this ConsentStatus status) => status == ConsentStatus.OptedIn ? OptedIn : OptedOut;

    /// <summary>Parses a status a client may set. Accepts <c>opted_in</c>/<c>opted_out</c> and the legacy <c>OptedIn</c>/<c>OptedOut</c>, case-insensitive.</summary>
    public static bool TryParseSettable(string? value, out ConsentStatus status)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case OptedIn or "optedin":
                status = ConsentStatus.OptedIn;
                return true;
            case OptedOut or "optedout":
                status = ConsentStatus.OptedOut;
                return true;
            default:
                status = default;
                return false;
        }
    }
}

public static class ConsentTransition
{
    /// <summary>Whether a stored status of <paramref name="from"/> accepts <paramref name="to"/>. Pending confirmation never replaces an opt-in.</summary>
    public static bool IsAllowed(ConsentStatus? from, ConsentStatus to) =>
        !(to == ConsentStatus.PendingConfirmation && from == ConsentStatus.OptedIn);
}
