namespace TarkovGammaAdjuster;

/// <summary>
/// Whether the app may change the display. There are two separate reasons for
/// "no", and turning the app back on only clears the first:
///
/// - Off: the user turned it off (Ctrl+Alt+Home or the tray menu).
/// - Failed: a display call failed or got stuck. Stays set until the app is
///   restarted, because carrying on is what could lead to a black screen.
///
/// Safe to use from any thread.
/// </summary>
internal sealed class OnOffSwitch
{
    private volatile bool _off;
    private int _failed; // 0 or 1. Nothing ever sets it back to 0.

    public bool IsOff => _off;
    public bool HasFailed => Volatile.Read(ref _failed) == 1;
    public bool AllowsChanges => !_off && !HasFailed;

    public void TurnOff() => _off = true;

    /// <summary>Returns false if a failure keeps the app off.</summary>
    public bool TryTurnOn()
    {
        if (HasFailed) return false;
        _off = false;
        return AllowsChanges; // a failure may have come in just now
    }

    /// <summary>Returns true only for the first failure.</summary>
    public bool Fail() => Interlocked.Exchange(ref _failed, 1) == 0;
}
