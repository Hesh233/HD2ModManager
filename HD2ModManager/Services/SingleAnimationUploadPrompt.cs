using System.Threading;
using System.Windows;
using System.Windows.Controls;
using HD2ModManager.ViewModels;

namespace HD2ModManager.Services;

/// <summary>
/// 上传动画后必须先问清楚"写回"还是"高位覆盖"：
/// 写回会重写现有动画 patch 的字节，没有任何回滚，所以提示必须写在选择窗口里而不是事后通知。
/// </summary>
internal static class SingleAnimationUploadPrompt
{
    internal static async Task<SingleAnimationUploadService.UploadMode?> ChooseAsync(
        string fileName, string modName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            SingleAnimationUploadService.UploadMode? result = null;
            var owner = Application.Current.MainWindow;
            var window = new Window
            {
                Title = "上传动画资源：选择写回方式",
                Width = 660,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Owner = owner?.IsVisible == true ? owner : null,
            };
            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock
            {
                Text = $"将把「{fileName}」里的动画重烘到「{modName}」的单骨架，并转换为该骨架的独立动画 ID。\n\n"
                    + "写回动画文件：直接替换现有动画 patch 里对应的动画 ID。\n"
                    + "   ⚠ 此操作不可撤回：原动画字节会被覆盖，管理器不保留回滚副本。\n"
                    + "   已有的高位覆盖条目会同时被撤销。\n\n"
                    + "高位覆盖：在配置页新增一个独立成员「[单骨架动画附加](原名称)」，\n"
                    + "   里面只有被替换的那几个动作，排在基础配套之后生效。\n"
                    + "   基础动画 patch 一个字节都不动；在配置页取消该成员或删掉它即可撤销。",
                TextWrapping = TextWrapping.Wrap,
            });
            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };
            var cancel = new Button { Content = "取消", IsCancel = true, MinWidth = 70, Margin = new Thickness(8) };
            var writeBack = new Button
            {
                Name = "UploadWriteBack",
                Content = "写回动画文件（不可撤回）",
                MinWidth = 190,
                Margin = new Thickness(8),
            };
            var overlay = new Button
            {
                Name = "UploadOverlay",
                Content = "高位覆盖（配置页新增成员）",
                IsDefault = true,
                MinWidth = 210,
                Margin = new Thickness(8),
            };
            writeBack.Click += (_, _) =>
            {
                result = SingleAnimationUploadService.UploadMode.WriteBack;
                window.DialogResult = true;
            };
            overlay.Click += (_, _) =>
            {
                result = SingleAnimationUploadService.UploadMode.Overlay;
                window.DialogResult = true;
            };
            buttons.Children.Add(cancel);
            buttons.Children.Add(writeBack);
            buttons.Children.Add(overlay);
            panel.Children.Add(buttons);
            window.Content = panel;
            using var registration = cancellationToken.Register(() =>
                window.Dispatcher.BeginInvoke(new Action(window.Close)));
            window.ShowDialog();
            return result;
        });
    }
}
