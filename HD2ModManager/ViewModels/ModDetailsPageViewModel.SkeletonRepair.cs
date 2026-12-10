using System.IO;
using HD2ModManager.Services;

namespace HD2ModManager.ViewModels;

public partial class ModDetailsPageViewModel
{
    private bool _skeletonRepairBusy;
    private string? _skeletonRepairNote;

    /// <summary>修复版本更新的骨骼：当前条目自身带动画 patch 时出现在详情页「资产标签」卡片下方。</summary>
    public RelayCommand RepairSkeletonVersionCommand =>
        _repairSkeletonVersionCommand ??= new(_ => _ = RepairSkeletonVersionAsync());
    private RelayCommand? _repairSkeletonVersionCommand;

    public bool ShowSkeletonRepair => TryGetRepairTarget(out _, out _);
    public bool CanRepairSkeletonVersion => ShowSkeletonRepair && !_skeletonRepairBusy && !_vpkBusy && !_animationUploadBusy;

    /// <summary>目标就是当前选中的骨架/动画条目自身，而不是去猜它的主骨架配套。</summary>
    private bool TryGetRepairTarget(out string directory, out string patch)
    {
        directory = string.Empty;
        patch = string.Empty;
        if (!TryGetCurrentNode(out var node)) return false;
        try
        {
            var candidate = IndependentSkeletonWorkflowService.DirectoryOf(_library, node);
            var resolved = SkeletonVersionRepairService.ResolveAnimationPatch(candidate);
            if (string.IsNullOrWhiteSpace(resolved)) return false;
            directory = candidate;
            patch = resolved;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>详情页备注：最近一次修复的 patch 与动画 ID。</summary>
    public string? SkeletonRepairNote
    {
        get => _skeletonRepairNote;
        private set
        {
            if (_skeletonRepairNote == value) return;
            _skeletonRepairNote = value;
            OnPropertyChanged(nameof(SkeletonRepairNote));
            OnPropertyChanged(nameof(HasSkeletonRepairNote));
        }
    }

    public bool HasSkeletonRepairNote => !string.IsNullOrWhiteSpace(_skeletonRepairNote);

    public string SkeletonRepairSummary => _skeletonRepairBusy
        ? "正在按当前游戏骨表修复动画，完成前其它操作已锁定。"
        : "把旧版本 90 通道动画按骨骼 hash 重映射为当前游戏 91 通道，补齐新增骨骼；整批修复后覆盖本配置的动画 patch 并自动部署。";

    internal void RefreshSkeletonRepairNote()
    {
        string? note = null;
        if (TryGetRepairTarget(out var directory, out _))
            note = SkeletonVersionRepairService.Describe(SkeletonVersionRepairService.ReadNote(directory));
        SkeletonRepairNote = note;
        OnPropertyChanged(nameof(ShowSkeletonRepair));
        OnPropertyChanged(nameof(CanRepairSkeletonVersion));
        OnPropertyChanged(nameof(SkeletonRepairSummary));
    }

    private async Task RepairSkeletonVersionAsync()
    {
        if (!CanRepairSkeletonVersion)
        {
            RunOnUiThread(() => _notifications?.Show(
                _skeletonRepairBusy || _vpkBusy || _animationUploadBusy
                    ? "上一个操作还在运行，请等它完成。"
                    : "该 Mod 没有可修复的动画 patch。",
                NotificationLevel.Warning));
            return;
        }
        if (!TryGetCurrentNode(out var node)) return;
        if (!TryGetRepairTarget(out var directory, out var patch))
        {
            RunOnUiThread(() => _notifications?.Show("该 Mod 目录里没有可识别的动画 patch，无法修复。", NotificationLevel.Warning));
            return;
        }

        // 与上传动画同一把锁：重写几百 MB patch 期间，不让另一个入口碰同一目录。
        _skeletonRepairBusy = true;
        _vpkBusy = true;
        VpkComponentStatus = "正在按当前游戏骨表修复动画，期间锁定其它模型操作。";
        RunOnUiThread(() =>
        {
            OnPropertyChanged(nameof(CanRepairSkeletonVersion));
            OnPropertyChanged(nameof(CanUploadAnimation));
            OnPropertyChanged(nameof(SkeletonRepairSummary));
        });
        var task = _backgroundTasks?.Enqueue(BackgroundTaskKind.RebuildVpk,
            "修复版本更新的骨骼", node.Metadata.Name,
            origin: "Mod 详情",
            userVisibleReason: $"按当前游戏骨表把 {patch} 内的动画从旧 90 通道重映射为 91 通道并补齐新增骨骼；修复后覆盖本配置的动画 patch。",
            suggestedAction: "完成后会自动部署到游戏目录；不自动启动游戏。原补丁已备份到 %LOCALAPPDATA%\\HD2ModManager\\skeleton-repair-backups。",
            retry: () => RepairSkeletonVersionAsync(),
            presentation: BackgroundTaskPresentation.Foreground);
        task?.MarkRunning("正在校验动画补丁格式");
        var progress = new Progress<string>(text => task?.UpdateStage(text));
        try
        {
            var result = await SkeletonVersionRepairService.RunAsync(_library, _profiles, node,
                text => ((IProgress<string>)progress).Report(text), task?.CancellationToken ?? CancellationToken.None)
                .ConfigureAwait(false);
            var changed = result.Animations.Where(row => !row.Unchanged).ToArray();
            var summary = result.Changed
                ? $"已修复 {changed.Length} 条动画（{result.Patch}），新增骨骼关键帧 {changed.Sum(row => row.AddedKeys)} 个，原补丁备份在 {result.BackupDirectory ?? "备份目录"}。"
                : "所有动画已是当前游戏 91 通道口径，无需重写。";
            if (!string.IsNullOrWhiteSpace(result.DeploymentError))
            {
                task?.MarkFailed(result.DeploymentError);
                RunOnUiThread(() => _notifications?.Show(
                    $"{summary} 但部署到游戏目录失败：{result.DeploymentError}。请解决部署问题后重新应用配置页。",
                    NotificationLevel.Error));
            }
            else
            {
                task?.MarkCompleted();
                RunOnUiThread(() => _notifications?.Show(summary + " 已部署到游戏目录，请进游戏验证。"));
            }
            RefreshSkeletonRepairNote();
        }
        catch (OperationCanceledException)
        {
            task?.MarkCanceled();
            RunOnUiThread(() => _notifications?.Show("骨骼版本修复已取消，未提交的部分保持原样。", NotificationLevel.Warning));
        }
        catch (Exception error)
        {
            task?.MarkFailed(error.Message);
            RunOnUiThread(() => _notifications?.Show("骨骼版本修复失败：" + error.Message, NotificationLevel.Error));
        }
        finally
        {
            _skeletonRepairBusy = false;
            _vpkBusy = false;
            RunOnUiThread(() =>
            {
                OnPropertyChanged(nameof(CanRepairSkeletonVersion));
                OnPropertyChanged(nameof(CanUploadAnimation));
                OnPropertyChanged(nameof(SkeletonRepairSummary));
            });
        }
    }
}
