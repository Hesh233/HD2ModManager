using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HD2ModManager.Views;

namespace HD2ModManager.Services;

internal static class VpkModelScalePolicy
{
    internal const double RecommendedMinimum = 0.9;
    internal const double RecommendedMaximum = 1.1;
    internal static bool IsValid(double value) => double.IsFinite(value) && value > 0 && value <= 10;
    internal static bool RequiresWarning(double value, bool skeletonVersion)
        => skeletonVersion && IsValid(value) && (value < RecommendedMinimum || value > RecommendedMaximum);
}

internal static class ModelScalePrompt
{
    internal static Task<double?> ShowAsync(string model, CancellationToken cancellationToken)
        => ShowCoreAsync(model, false, cancellationToken);
    internal static Task<double?> ShowSkeletonAsync(string model, CancellationToken cancellationToken)
        => ShowCoreAsync(model, true, cancellationToken);

    // 保留原签名给现有反射冒烟测试；带视界的入口走独立重载。
    internal static StackPanel BuildScalePanel(string model, bool skeletonVersion, Action<double> accepted, Func<double, bool> confirmOutsideRange)
        => BuildScalePanelCore(model, skeletonVersion, accepted, confirmOutsideRange, null);

    private static StackPanel BuildScalePanelCore(string model, bool skeletonVersion, Action<double> accepted,
        Func<double, bool> confirmOutsideRange, ScaleVisionCompareControl? compare)
    {
        var input = new TextBox { Name = "ModelScaleInput", Text = "1", Margin = new Thickness(0, 12, 0, 8) };
        var error = new TextBlock { Name = "ModelScaleError", Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = $"{model}\n模型大小倍率（默认 1）"
            + (skeletonVersion ? "\n骨架版本建议 0.9–1.1；超出建议范围需再次确认。" : string.Empty), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        if (compare is not null)
        {
            // 输入倍率时实时改模型大小；摄像机与参考图不变。非法输入时保持上一帧。
            input.TextChanged += (_, _) =>
            {
                if (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var live)
                    && VpkModelScalePolicy.IsValid(live))
                    compare.SetScale(live);
            };
            panel.Children.Add(compare);
        }
        panel.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "取消", IsCancel = true, MinWidth = 70, Margin = new Thickness(8) });
        var accept = new Button { Name = "ConfirmModelScale", Content = skeletonVersion ? "下一步" : "开始转换", IsDefault = true, MinWidth = 90, Margin = new Thickness(8) };
        accept.Click += (_, _) =>
        {
            if (!double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !VpkModelScalePolicy.IsValid(value))
            { error.Text = "请输入大于 0 且不超过 10 的数值，例如 1.0。"; return; }
            if (VpkModelScalePolicy.RequiresWarning(value, skeletonVersion) && !confirmOutsideRange(value))
            { error.Text = "已返回倍率输入，请修改后再次确认。"; input.Focus(); input.SelectAll(); return; }
            accepted(value); // 明确选“是”时原值继续，不夹取到建议范围。
        };
        buttons.Children.Add(accept); panel.Children.Add(buttons);
        return panel;
    }

    private static async Task<double?> ShowCoreAsync(string model, bool skeletonVersion, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // 几何解析放到 UI 线程之外，避免大 VPK 卡界面。
        // 注意：解析完成后必须切回 UI 线程再构造 WPF 控件 —— 控件构造、Freezable 与
        // Viewport3D 都要求 STA，早先版本在 ConfigureAwait(false) 之后直接 new，
        // 异常被空 catch 吞掉，于是开关明明开着却静默退回旧的窄倍率框。
        ScalePreviewMesh? preview = null;
        if (skeletonVersion && SettingsService.GetEnableScaleVisionCompare())
        {
            var request = ScaleVisionContext.Current;
            if (request is null || !string.Equals(request.ModelName, model, StringComparison.OrdinalIgnoreCase))
            {
                LogService.Warn($"倍率视界：未找到模型「{model}」的几何上下文，已退回原倍率输入框。");
            }
            else
            {
                try
                {
                    preview = await request.LoadAsync(cancellationToken).ConfigureAwait(false);
                    if (preview is null)
                        LogService.Warn($"倍率视界：模型「{model}」没有可预览几何，已退回原倍率输入框。");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    LogService.Warn($"倍率视界：模型「{model}」几何解析失败，已退回原倍率输入框。{ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        // InvokeAsync 的委托始终在 UI 线程执行，控件构造与 ShowDialog 都在这里完成。
        return await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            ScaleVisionCompareControl? compare = null;
            if (preview is not null)
            {
                try { compare = new ScaleVisionCompareControl(preview); }
                catch (Exception ex)
                {
                    LogService.Error($"倍率视界：对比控件创建失败，已退回原倍率输入框。{ex}");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var owner = Application.Current.MainWindow;
            var window = new Window { Title = "导入 VPK 模型",
                Width = compare is null ? 420 : 760, SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize, Owner = owner?.IsVisible == true ? owner : null,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            double value = 1;
            var panel = BuildScalePanelCore(model, skeletonVersion, scale => { value = scale; window.DialogResult = true; }, scale =>
                MessageBox.Show(window, $"你填写的模型大小倍率为 {scale.ToString("G", CultureInfo.InvariantCulture)}。\n"
                    + "骨架版本建议使用 0.9–1.1；当前值超出建议范围。\n"
                    + "是否仍按填写的倍率继续？\n选择“否”返回上级修改倍率；选择“是”保留当前参数。",
                    "骨架模型倍率超出建议范围", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes,
                compare);
            window.Content = panel;
            window.Loaded += (_, _) => { var input = panel.Children.OfType<TextBox>().Single(); input.Focus(); input.SelectAll(); };
            using var registration = cancellationToken.Register(() => window.Dispatcher.BeginInvoke(new Action(window.Close)));
            // 倍率确认后窗口关闭，内嵌的对比视口随之自动关闭。
            return window.ShowDialog() == true ? (double?)value : null;
        });
    }
}
