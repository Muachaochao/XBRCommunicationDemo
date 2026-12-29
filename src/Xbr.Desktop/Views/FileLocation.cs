using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using TKCode.Arc.Icons.Lucide;
using Xbr.Desktop.ViewModels;

namespace Xbr.Desktop.Views;

// Picking a path must never load untrusted input or overwrite a data file by itself.
public sealed class FileLocation : TextBox
{
    protected override Type StyleKeyOverride => typeof(TextBox);
    public string Extension { get; set; } = "xml";
    public string Purpose { get; set; } = "配置";
    public bool SaveOnly { get; set; }

    protected override void OnInitialized()
    {
        base.OnInitialized();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        if (!SaveOnly) buttons.Children.Add(MakeButton(false));
        buttons.Children.Add(MakeButton(true));
        InnerRightContent = buttons;
        AutomationProperties.SetName(this, Purpose + "路径");
    }

    private Button MakeButton(bool save)
    {
        var hint = save ? $"选择{Purpose}保存位置" : $"选择已有的{Purpose}文件";
        var button = new Button
        {
            Content = new LucideIcon { Kind = save ? LucideIconKind.Save : LucideIconKind.FolderOpen, Size = 15 },
            Padding = new Thickness(6, 3),
            MinHeight = 24,
            MinWidth = 25,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        button.Classes.Add("surface");
        AutomationProperties.SetName(button, hint);
        ToolTip.SetTip(button, hint + "，选好后再点右侧操作按钮");
        button.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage || DataContext is not MainViewModel vm) return;
            try
            {
                string? directory = null;
                string? name = null;
                if (!string.IsNullOrWhiteSpace(Text))
                {
                    try { directory = Path.GetDirectoryName(Path.GetFullPath(Text)); name = Path.GetFileName(Text); }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
                }
                using var folder = Directory.Exists(directory) ? await storage.TryGetFolderFromPathAsync(directory!) : null;
                var type = new FilePickerFileType($"{Purpose} (*.{Extension})") { Patterns = [$"*.{Extension}"] };
                using var file = save
                    ? await storage.SaveFilePickerAsync(new()
                    {
                        Title = hint,
                        SuggestedStartLocation = folder,
                        SuggestedFileName = name,
                        DefaultExtension = Extension,
                        FileTypeChoices = [type],
                        ShowOverwritePrompt = true
                    })
                    : (await storage.OpenFilePickerAsync(new()
                    {
                        Title = hint,
                        SuggestedStartLocation = folder,
                        FileTypeFilter = [type, FilePickerFileTypes.All],
                        AllowMultiple = false
                    })).FirstOrDefault();
                if (file == null || DataContext != vm) return;
                var path = file.TryGetLocalPath() ?? throw new InvalidOperationException("请选择本机文件。");
                SetCurrentValue(TextProperty, path);
                vm.HasError = false;
                vm.LastAction = $"已选择{Purpose}路径，等待执行。";
            }
            catch (Exception ex)
            {
                vm.HasError = true;
                vm.LastAction = "选择文件失败 · " + ex.Message;
            }
        };
        return button;
    }
}
