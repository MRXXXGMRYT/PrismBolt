using System.Runtime.InteropServices;

namespace PrismBolt.App.Services;

/// <summary>Keeps the OS awake while at least one marked tab is playing media.</summary>
public sealed class PowerKeepAwakeService
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;

    private readonly FileLogger _log;
    private bool _active;

    public PowerKeepAwakeService(FileLogger log)
    {
        _log = log;
    }

    public bool IsActive => _active;

    public void SetKeepAwake(bool active)
    {
        if (_active == active)
        {
            return;
        }

        _active = active;
        try
        {
            var flags = active ? EsContinuous | EsSystemRequired : EsContinuous;
            if (SetThreadExecutionState(flags) == 0 && active)
            {
                _log.Warn("SetThreadExecutionState failed; keep-awake may not hold");
            }
        }
        catch (Exception ex)
        {
            _log.Warn($"Keep-awake update failed: {ex.Message}");
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}
