using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using HD2ModCore.Domain;
using HD2ModManager.Services;

namespace HD2ModManager.ViewModels;

public sealed partial class ProfilePageViewModel
{
    private string _skeletonPhysicsSyncHint = string.Empty;
    public string SkeletonPhysicsSyncHint
    {
        get => _skeletonPhysicsSyncHint;
        private set => SetField(ref _skeletonPhysicsSyncHint, value);
    }

    private bool CanRunProfileOperation() => !_disposed && !_isRunningProfileOperation && _profiles.SelectedProfile is not null;

    private void SetProfileOperationRunning(bool running)
    {
        _isRunningProfileOperation = running;
        RaiseProfileOperationCanExecuteChanged();
    }

    private void RaiseProfileOperationCanExecuteChanged()
    {
        SyncSkeletonPhysicsCommand.RaiseCanExecuteChanged();
        ActivateProfileCommand.RaiseCanExecuteChanged();
    }

    private Task SyncSelectedSkeletonPhysicsAsync()
        => _profiles.SelectedProfile is { } selected ? SyncSkeletonPhysicsAsync(selected) : Task.CompletedTask;

    private Task RetrySkeletonPhysicsSyncAsync(ProfileId profileId)
    {
        if (_disposed || _isRunningProfileOperation) return Task.CompletedTask;
        if (_profiles.All().FirstOrDefault(profile => profile.Id == profileId) is { } profile)
            return SyncSkeletonPhysicsAsync(profile);
        SkeletonPhysicsSyncHint = "同步失败：要重试的配置已不存在。";
        return Task.CompletedTask;
    }

    private async Task SyncSkeletonPhysicsAsync(Profile selected)
    {
        if (_disposed || _isRunningProfileOperation) return;
        SetProfileOperationRunning(true);
        var subject = $"「{selected.Name}」";
        var dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
        BackgroundTaskItem? task = null;
        var reporting = true;
        void ReportStage(string stage)
        {
            void Update()
            {
                if (!reporting) return;
                SkeletonPhysicsSyncHint = $"{subject} 同步中：{stage}…";
                task?.UpdateStage(stage);
            }
            if (dispatcher is null || dispatcher.CheckAccess()) Update();
            else _ = dispatcher.InvokeAsync(Update);
        }

        try
        {
            task = _backgroundTasks?.Enqueue(
                BackgroundTaskKind.Other,
                "骨架和物理配置同步",
                selected.Name,
                origin: "配置页",
                userVisibleReason: "同步所选配置的本地骨架登记，不激活配置、不部署。",
                suggestedAction: "如需在游戏中生效，请确认所选配置后点「应用到游戏」。",
                retry: () => RetrySkeletonPhysicsSyncAsync(selected.Id),
                presentation: BackgroundTaskPresentation.Foreground);
            SkeletonPhysicsSyncHint = $"{subject} 同步中：正在检查本地骨架和物理配套…";
            task?.MarkRunning("正在检查本地骨架和物理配套");
            var token = task?.CancellationToken ?? CancellationToken.None;
            // Capture the clicked profile before queuing work; later selection changes are unrelated.
            var result = await Task.Run(() => SkeletonModelConfigSyncService.RunAsync(_library, selected, ReportStage, token), token);
            LogService.Info($"骨架与物理本地同步完成（未部署）：配置={subject}，模型={result.Models}，交付包={result.Patches}，物理配置={result.PhysicsAdded}，写入={result.Written}。{result.Message}");
            SkeletonPhysicsSyncHint = $"{subject} 本地同步完成（未部署）：{result.Message}";
            task?.MarkCompleted();
        }
        catch (OperationCanceledException)
        {
            SkeletonPhysicsSyncHint = $"{subject} 同步已取消。已写入的本地更改不会回退；可以重新同步。";
            task?.MarkCanceled();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception
            or JsonException or OverflowException or ArgumentException)
        {
            LogService.Warn($"{subject} 骨架与物理本地同步失败：{exception.Message}");
            SkeletonPhysicsSyncHint = $"{subject} 同步失败：{exception.Message}";
            task?.MarkFailed(exception.Message);
        }
        finally
        {
            reporting = false;
            SetProfileOperationRunning(false);
        }
    }
}
