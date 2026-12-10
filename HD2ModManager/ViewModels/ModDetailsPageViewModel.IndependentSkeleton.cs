using System.IO;
using HD2ModManager.Services;

namespace HD2ModManager.ViewModels;

public partial class ModDetailsPageViewModel
{
    private RelayCommand? _updateIndependentSkeletonCommand;
    public RelayCommand UpdateIndependentSkeletonCommand => _updateIndependentSkeletonCommand ??= new(_ => _ = UpdateIndependentSkeletonAsync());
    public bool CanUpdateIndependentSkeleton => TryGetCurrentNode(out var node) && IndependentSkeletonWorkflowService.TryResolveModel(_library, node, out _);

    private async Task UpdateIndependentSkeletonAsync()
    {
        if (_vpkBusy) { VpkComponentStatus = "上一个模型操作还在运行，请等它完成。"; return; }
        if (!TryGetCurrentNode(out var node)) return;
        _vpkBusy = true;
        var task = _backgroundTasks?.Enqueue(BackgroundTaskKind.RebuildVpk, "更新独立骨架与登记/profile", node.Metadata.Name,
            origin: "Mod 详情", userVisibleReason: "按真实模型更新配套；bind/config 未变时复用动画，同步登记、换甲别名和 profile。",
            suggestedAction: "完成后由你手动应用并测试，不自动启动游戏。", retry: () => UpdateIndependentSkeletonAsync(),
            presentation: BackgroundTaskPresentation.Foreground);
        task?.MarkRunning("正在检查模型与现有配套关联");
        var progress = new Progress<string>(text => { if (task is not null) task.UpdateStage(text); VpkComponentStatus = text; });
        var mappingShell=System.Windows.Application.Current?.MainWindow?.DataContext as ShellViewModel;
        var mappingLocked=false;
        try
        {
            if(mappingShell is not null)mappingLocked=await mappingShell.BeginExistingArmorRegistryWorkspaceEditAsync();
            var result = await IndependentSkeletonWorkflowService.UpdateAsync(_library, _profiles, _derivedState.InformationCenter,
                node, text => ((IProgress<string>)progress).Report(text), task?.CancellationToken ?? CancellationToken.None);
            task?.SetOutputArtifacts(result.StagingRoot, Path.Combine(result.StagingRoot, "build", "runtime", "independent-animation.json"));
            task?.MarkCompleted();
            VpkComponentStatus = result.Rebaked ? "独立骨架已更新，登记/profile 已同步；待手动应用。" : "动画已复用，当前换甲别名/profile与该护甲映射已同步；待手动应用。";
        }
        catch (OperationCanceledException) { task?.MarkCanceled(); VpkComponentStatus = "独立骨架更新已取消，未提交的旧配套保持。"; }
        catch (Exception error) { task?.MarkFailed(error.Message); VpkComponentStatus = "独立骨架更新未完成：" + error.Message; }
        finally
        {
            _vpkBusy = false;
            if(mappingLocked && mappingShell is not null)
            {
                mappingShell.EndArmorRegistryWorkspaceEdit();
                try { await mappingShell.ReloadArmorRegistryWorkspaceAsync(); }
                catch(Exception reloadError) { LogService.Warn("刷新护甲映射页失败（工作区提交保持）："+reloadError.Message); }
            }
        }
    }
}
