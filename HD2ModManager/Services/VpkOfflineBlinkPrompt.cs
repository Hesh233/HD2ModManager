using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HD2ModManager.Services;

internal static class VpkOfflineBlinkPrompt
{
    internal sealed record Choice(VpkOfflineBlinkOptions? Options);

    internal static async Task<Choice?> ShowBindingUnsupportedAsync(string model, double modelScale, string reason, CancellationToken token)
        => await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var scale = modelScale.ToString("G", System.Globalization.CultureInfo.InvariantCulture);
            var panel = new StackPanel { Margin = new Thickness(20) };
            var owner = Application.Current.MainWindow;
            var window = new Window { Title = "本次选择不能制作眨眼", Width = 505, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, Content = panel, Owner = owner?.IsVisible == true ? owner : null,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            panel.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap,
                Text = $"「{model}」当前倍率：{scale}。\n\n{reason}\n\n可继续导入普通单骨架，或取消本次导入后重选。" });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(new Button { Content = "取消导入", IsCancel = true, IsDefault = true,
                Margin = new Thickness(6), Padding = new Thickness(8, 4, 8, 4) });
            var skip = new Button { Content = "继续导入（不制作眨眼）", Margin = new Thickness(6), Padding = new Thickness(8, 4, 8, 4) };
            skip.Click += (_, _) => window.DialogResult = true;
            buttons.Children.Add(skip);
            panel.Children.Add(buttons);
            using var registration = token.Register(() => window.Dispatcher.BeginInvoke(new Action(window.Close)));
            return window.ShowDialog() == true ? new Choice(null) : null;
        });

    internal static Task<Choice?> ShowAsync(string model, string sourceSha, CancellationToken token)
        => ShowCoreAsync(model, sourceSha, null, token);

    internal static Task<Choice?> ShowStudioAsync(string model, VpkOfflineBlinkOptions studioOptions, CancellationToken token)
        => ShowCoreAsync(model, studioOptions.SourceSha256, studioOptions, token);

    private static async Task<Choice?> ShowCoreAsync(string model, string sourceSha,
        VpkOfflineBlinkOptions? studioOptions, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            var input = new TextBox { Text = VpkOfflineBlinkOptions.DefaultInterval, Margin = new Thickness(0, 10, 0, 8) };
            var panel = new StackPanel { Margin = new Thickness(20) };
            var owner = Application.Current.MainWindow;
            var window = new Window { Title = "制作独立眨眼动画", Width = 475, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, Content = panel, Owner = owner?.IsVisible == true ? owner : null,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            var error = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
            var sourceHint = studioOptions?.StudioInput is { } studio
                ? FormattableString.Invariant($"\n{(studio.SourceVpkPath is null ? "已验证 ZIP 中的眨眼形态键" : "已通过源 VPK 校正 ZIP 的旧版眨眼通道")}；眨眼随模型倍率 {studio.RelativeScale:G} 缩放。")
                : "";
            panel.Children.Add(new TextBlock { Text = $"「{model}」是否制作眨眼？填写随机间隔（秒），默认 4-6。{sourceHint}\n眨眼固定使用独立头盔槽，由 12 个进程离线烘焙，不使用 Lua 计时。制作会新建模型和动画配套，不覆盖旧版本。", TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(input);
            panel.Children.Add(error);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "取消导入", IsCancel = true, Margin = new Thickness(6), Padding = new Thickness(8,4,8,4) };
            var skip = new Button { Content = "不制作", Margin = new Thickness(6), Padding = new Thickness(8,4,8,4) };
            var accept = new Button { Content = "制作眨眼", IsDefault = true, Margin = new Thickness(6), Padding = new Thickness(8,4,8,4) };
            string? interval = null;
            accept.Click += (_, _) =>
            {
                try { interval = VpkOfflineBlinkOptions.ParseInterval(input.Text); }
                catch (ArgumentException ex) { error.Text = ex.Message; return; }
                window.DialogResult = true;
            };
            skip.Click += (_, _) => window.DialogResult = true;
            foreach (var button in new[] { cancel, skip, accept }) buttons.Children.Add(button);
            panel.Children.Add(buttons);
            window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
            using var registration = token.Register(() => window.Dispatcher.BeginInvoke(new Action(window.Close)));
            if (window.ShowDialog() != true) return null;
            if (interval is null) return new Choice(null);
            token.ThrowIfCancellationRequested();
            return new Choice(new VpkOfflineBlinkOptions(sourceSha, interval, HeadMergeIntoBody: false)
                { StudioInput = studioOptions?.StudioInput });
        });
    }
}
