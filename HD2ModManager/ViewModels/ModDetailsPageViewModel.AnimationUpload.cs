using System.IO;
using System.Threading;
using HD2ModCore.Domain;
using HD2ModManager.Services;

namespace HD2ModManager.ViewModels;

public partial class ModDetailsPageViewModel
{
    private bool _animationUploadBusy;
    private string? _animationUploadNote;

    /// <summary>上传动画资源替换自定义动画；只在单骨架动画配套详情页显示。</summary>
    public RelayCommand UploadAnimationCommand =>
        _uploadAnimationCommand ??= new(_ => RequestAnimationUpload());
    private RelayCommand? _uploadAnimationCommand;

    /// <summary>由视图接住：文件对话框必须由视图/壳来开。</summary>
    public event EventHandler? UploadAnimationFileRequested;

    /// <summary>
    /// 上传动画资源替换自定义动画；只在单骨架动画配套详情页显示。
    /// 两条单骨架路线都支持：spawn 配套与同 id 覆盖主动画共用打包期产出的
    /// animation-id-map.json，上传时按表换算 id 并按该包的通道数重烘。
    /// </summary>
    public bool ShowAnimationUpload
        => ShowPrimarySkeletonCard;
    public bool CanUploadAnimation => ShowAnimationUpload && !_animationUploadBusy && !_vpkBusy;

    /// <summary>详细页备注：最近 10 个被替换的原动画 ID、本次使用的模式与附加 patch。</summary>
    public string? AnimationUploadNote
    {
        get => _animationUploadNote;
        private set
        {
            if (_animationUploadNote == value) return;
            _animationUploadNote = value;
            OnPropertyChanged(nameof(AnimationUploadNote));
            OnPropertyChanged(nameof(HasAnimationUploadNote));
        }
    }

    public bool HasAnimationUploadNote => !string.IsNullOrWhiteSpace(_animationUploadNote);

    public string AnimationUploadSummary => _animationUploadBusy
        ? "正在重烘上传的动画，完成前其它操作已锁定。"
        : "上传动画资源按名字匹配本骨架后批量重烘；可写回原动画 ID，或在配置页新增一个只含这几个动作的独立成员。";

    internal void RefreshAnimationUploadNote()
    {
        string? note = null;
        if (TryGetPrimaryCompanionDirectory(out var directory))
            note = SingleAnimationUploadService.Describe(SingleAnimationUploadService.ReadNote(directory));
        AnimationUploadNote = note;
        OnPropertyChanged(nameof(ShowAnimationUpload));
        OnPropertyChanged(nameof(CanUploadAnimation));
        OnPropertyChanged(nameof(AnimationUploadSummary));
    }

    private void RequestAnimationUpload()
    {
        if (!CanUploadAnimation)
        {
            RunOnUiThread(() => _notifications?.Show(
                _animationUploadBusy || _vpkBusy ? "上一个操作还在运行，请等它完成。" : "该 Mod 没有可上传动画的单骨架配套。",
                NotificationLevel.Warning));
            return;
        }
        UploadAnimationFileRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>视图选好文件后调用：先问写回还是高位覆盖，再进入后台任务。</summary>
    internal async Task BeginAnimationUploadAsync(string uploadPath)
    {
        if (!CanUploadAnimation)
        {
            RunOnUiThread(() => _notifications?.Show("当前不能上传动画（有操作正在运行）。", NotificationLevel.Warning));
            return;
        }
        if (!TryGetCurrentNode(out var node)) return;
        var mode = await SingleAnimationUploadPrompt.ChooseAsync(
            Path.GetFileName(uploadPath), node.Metadata.Name, CancellationToken.None).ConfigureAwait(false);
        if (mode is null) return;
        await RunAnimationUploadAsync(node, uploadPath, mode.Value).ConfigureAwait(false);
    }

    private async Task RunAnimationUploadAsync(ModNode node, string uploadPath, SingleAnimationUploadService.UploadMode mode)
    {
        // 转换任务全程锁住操作：既有本卡按钮，也复用模型操作的忙标志，
        // 避免重写 400MB patch 时另一个入口同时改同一目录。
        _animationUploadBusy = true;
        _vpkBusy = true;
        VpkComponentStatus = "正在重烘上传的动画，期间锁定其它模型操作。";
        RunOnUiThread(() =>
        {
            OnPropertyChanged(nameof(CanUploadAnimation));
            OnPropertyChanged(nameof(AnimationUploadSummary));
        });
        var task = _backgroundTasks?.Enqueue(BackgroundTaskKind.RebuildVpk,
            SingleAnimationUploadService.ModeName(mode) + "：上传动画重烘", node.Metadata.Name,
            origin: "Mod 详情",
            userVisibleReason: mode == SingleAnimationUploadService.UploadMode.WriteBack
                ? "替换基础动画 patch 中对应的动画 ID；此操作不可撤回。"
                : "在配置页新增一个独立成员「[单骨架动画附加](原名称)」，只含被替换的那几个动作，排在基础配套之后生效。",
            suggestedAction: "完成后会自动部署到游戏目录；不自动启动游戏。",
            retry: () => RunAnimationUploadAsync(node, uploadPath, mode),
            presentation: BackgroundTaskPresentation.Foreground);
        task?.MarkRunning("正在校验上传内容并按名字匹配骨架");
        var progress = new Progress<string>(text => task?.UpdateStage(text));
        try
        {
            var result = await SingleAnimationUploadService.RunAsync(_library, _profiles, node, uploadPath, mode,
                text => ((IProgress<string>)progress).Report(text), task?.CancellationToken ?? CancellationToken.None)
                .ConfigureAwait(false);
            var ids = result.Animations.Select(row => row.NativeId).ToArray();
            var listed = string.Join("、", ids.Take(10));
            var suffix = ids.Length > 10 ? $"（共 {ids.Length} 个，仅列最新 10 个）" : string.Empty;
            var same = result.ContentChanged ? string.Empty : "（内容与现有文件一致，未改动文件）";
            // 部署失败要单独说清楚：上传本身成功但文件没进游戏目录时，
            // 只报"完成"会让人以为已经生效，进游戏一看没变化就以为功能坏了。
            if (!string.IsNullOrWhiteSpace(result.DeploymentError))
            {
                task?.MarkFailed(result.DeploymentError);
                RunOnUiThread(() => _notifications?.Show(
                    $"{result.Mode}完成，但部署到游戏目录失败：{result.DeploymentError}。"
                    + $"已重烘 {result.Animations.Count} 个动画，替换原动画 id {listed}{suffix}{same}；"
                    + "请解决部署问题后重新应用配置页。",
                    NotificationLevel.Error));
            }
            else
            {
                task?.MarkCompleted();
                RunOnUiThread(() => _notifications?.Show(
                    $"{result.Mode}完成：已重烘 {result.Animations.Count} 个动画，替换原动画 id {listed}{suffix}{same}；"
                    + (mode == SingleAnimationUploadService.UploadMode.Overlay
                        ? $"配置页已新增独立成员「{result.OverlayEntryName}」，排在基础配套之后生效。"
                        : "基础动画 patch 已直接改写，不可撤回。")
                    + " 已部署到游戏目录，请进游戏验证。"));
            }
            RefreshAnimationUploadNote();
        }
        catch (OperationCanceledException)
        {
            task?.MarkCanceled();
            RunOnUiThread(() => _notifications?.Show("上传动画任务已取消，未提交的部分保持原样。", NotificationLevel.Warning));
        }
        catch (Exception error)
        {
            task?.MarkFailed(error.Message);
            RunOnUiThread(() => _notifications?.Show("上传动画失败：" + error.Message, NotificationLevel.Error));
        }
        finally
        {
            _animationUploadBusy = false;
            _vpkBusy = false;
            RunOnUiThread(() =>
            {
                OnPropertyChanged(nameof(CanUploadAnimation));
                OnPropertyChanged(nameof(AnimationUploadSummary));
            });
        }
    }
}
