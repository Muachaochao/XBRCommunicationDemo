namespace Xbr.Desktop.ViewModels;

/// <summary>Only schedules view updates. Data collection is independent of attached views.</summary>
public interface IProtocolFeed
{
    event Action? Changed;
    void Refresh(bool force = false);
}
