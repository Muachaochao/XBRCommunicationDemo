using Xbr.Communication;

namespace Xbr.Desktop.ViewModels;

public partial class MainViewModel
{
    public const int S7BrowserTab = 18;
    public double S7GridHeight => Math.Clamp(PlotViewport - 337, 176, 640);
    public S7Browser? Browser { get; private set; }

    private void SetS7Samples()
    {
        SimulationRows.Clear();
        SimulationRows.Add(new() { Name = "入口温度", Address = S7Training.First, TimeMilliseconds = "200",
            Expression = "(short)(52 + 9 * Math.Sin(x / 9.0))", Mark = "Int16" });
        SimulationRows.Add(new() { Name = "出口温度", Address = S7Training.Second, TimeMilliseconds = "200",
            Expression = "(short)(35 + 6 * Math.Cos(x / 7.0))", Mark = "Int16" });
    }

    internal Task ExecuteBrowserAsync(Func<Task> work) => Run(work);
    internal void WriteBrowserLog(string message) => Log(message);
    internal void StartBrowserLoop(int delay)
    {
        if (Browser == null || !Browser.CanRefresh) return;
        CancelRepeatedWrite();
        polling?.Dispose();
        polling = new();
        IsPolling = true;
        HasError = false;
        pollingTask = RefreshS7Async(Browser, delay, polling.Token);
    }

    private async Task RefreshS7Async(S7Browser browser, int delay, CancellationToken token)
    {
        browser.Refreshing = true;
        try
        {
            while (!token.IsCancellationRequested)
            {
                await browser.RefreshVisibleAsync(token);
                await Task.Delay(delay, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            HasError = true;
            browser.Message = "自动刷新停止 · " + ex.Message;
            Log(browser.Message);
        }
        finally { browser.Refreshing = false; IsPolling = false; }
    }

    internal void PauseBrowser()
    {
        if (Browser?.Refreshing == true) polling?.Cancel();
    }

    internal void ApplyS7Variable(S7Symbol field, bool symbolic)
    {
        Address = symbolic ? field.Path : field.Address;
        RememberAddress(Address);
        if (field.ValueType != null && Types.Contains(field.ValueType)) DataType = field.ValueType;
        Length = "1";
        if (!symbolic) BatchAddress = field.Address;
        SelectedTab = 0;
        Log("已填入读取地址 · " + Address);
    }

    internal void AddS7Variable(S7Symbol field, string code)
    {
        if (!CanEditTable) throw new InvalidOperationException("请先停止采集，再修改数据表。");
        var row = Tags.FirstOrDefault(r => r.Address == field.Address && r.DataTypeCode == code);
        if (row == null)
        {
            if (Tags.Count >= 200) throw new InvalidOperationException("数据表最多 200 项。");
            row = new() { Name = field.Name, Address = field.Address, DataTypeCode = code };
            TrackRow(row);
            Tags.Add(row);
        }
        SelectedTag = row;
        TableStatus = $"{Tags.Count} 个点位";
        SelectedTab = 2;
        Log($"数据表已定位到 {row.Name} · {field.Address}");
    }
}
