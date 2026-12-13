namespace BaBaBooeyStrap.Integrations.Window;

public interface IWindowManipulation : IDisposable
{
    void StartHook();
    void StopHook();
    Task StartHookAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        StartHook();
        return Task.CompletedTask;
    }
    Task StopHookAsync(CancellationToken ct = default)
    {
        StopHook();
        return Task.CompletedTask;
    }
    bool SetCustomTitle(nint hWnd, string template, IReadOnlyDictionary<string, string> placeholders);
    void UpdateTitlePlaceholders(IReadOnlyDictionary<string, string> placeholders) { }
    bool SetCustomIcon(nint hWnd, string iconPath);
    bool SetBorderlessFullscreen(nint hWnd, bool enabled);
}
