namespace TarkovGammaAdjuster;

/// <summary>
/// Spots Tarkov's window moving to another monitor, given which monitor it is on
/// at regular short intervals. Reports a move once, and only after two checks in
/// a row agree, so dragging a window along the edge doesn't cause a burst of writes.
/// </summary>
internal sealed class MonitorMoveDetector
{
    private nint _settled; // 0 = not known yet
    private nint _candidate;

    /// <summary>Forget what was seen, e.g. because Tarkov lost focus.</summary>
    public void Reset() => _settled = _candidate = 0;

    /// <summary>Returns true when the window has moved. 0 means the monitor can't be told right now.</summary>
    public bool HasMoved(nint monitor)
    {
        if (monitor == 0 || monitor == _settled)
        {
            _candidate = 0;
            return false;
        }
        if (_settled == 0)
        {
            _settled = monitor; // first look: gaining focus already wrote to this monitor
            return false;
        }
        if (monitor != _candidate)
        {
            _candidate = monitor;
            return false;
        }
        _settled = monitor;
        _candidate = 0;
        return true;
    }
}
