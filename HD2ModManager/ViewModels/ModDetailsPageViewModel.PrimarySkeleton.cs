using System.IO;
using System.Text.Json;
using HD2ModCore.Domain;
using HD2ModManager.Services;

namespace HD2ModManager.ViewModels;

public partial class ModDetailsPageViewModel
{
    private const string PrimarySkeletonMarker = "primary-skeleton.json";
    private const string PrimarySkeletonContract = "hd2-primary-skeleton-v2";
    private bool _primarySkeletonBusy;
    private bool _isPrimarySkeleton;

    /// <summary>全局唯一主骨架开关；只显示在单骨架动画配套 Mod 的详情页。</summary>
    public bool IsPrimarySkeleton
    {
        get => _isPrimarySkeleton;
        set
        {
            if (!ShowPrimarySkeletonToggle)
            {
                // 主骨架已停用：界面没有开关，任何来源的写入都不应改变落盘状态。
                OnPropertyChanged(nameof(IsPrimarySkeleton));
                return;
            }
            if (_disposed || _primarySkeletonBusy) { OnPropertyChanged(nameof(IsPrimarySkeleton)); return; }
            if (_isPrimarySkeleton == value) return;
            var previous = _isPrimarySkeleton;
            _isPrimarySkeleton = value;
            OnPropertyChanged(nameof(IsPrimarySkeleton));
            _ = TogglePrimarySkeletonAsync(value, previous);
        }
    }

    public bool ShowPrimarySkeletonCard => TryGetPrimaryCompanionDirectory(out _);

    /// <summary>
    /// 单骨架动画包已改为方案 A（Unit/Bones/StateMachine 同 id 覆盖原生 avatar）：
    /// 不再存在"主路线 vs 独立路线"的选择，详情页整块隐藏这个开关与它的功能。
    /// 卡片保留是因为动画上传入口和备注长在这张卡上。
    /// </summary>
    public bool ShowPrimarySkeletonToggle => false;

    public bool CanTogglePrimarySkeleton => ShowPrimarySkeletonToggle && ShowPrimarySkeletonCard && !_primarySkeletonBusy;

    public string PrimarySkeletonSummary => _primarySkeletonBusy
        ? "正在更新主路线选择，请稍候。"
        : _isPrimarySkeleton
            ? "已选为主路线骨架；动画仍使用独立 ID，不会覆盖原生动画。"
            : "开启后选为主路线骨架；动画 ID 保持不变，仅影响认证配套骨架的优先路由。";

    internal void RefreshPrimarySkeleton()
    {
        // 开关必须反映落盘的 primary-skeleton.json：运行期真正读取的就是这个 mode，
        // 只比对 settings 会在打包/导入后出现“显示关闭、实际仍走主路线”的反向错觉。
        if (!ShowPrimarySkeletonToggle)
        {
            // 主骨架已停用：不读 marker、不探测（方案 A 包的 profile 探测没有意义）。
            _isPrimarySkeleton = false;
            RaisePrimarySkeletonState();
            OnPropertyChanged(nameof(ShowPrimarySkeletonCard));
            return;
        }
        if (TryGetPrimaryCompanionDirectory(out var directory))
        {
            if (TryReadPrimaryMarkerMode(directory, out var mode))
            {
                _isPrimarySkeleton = mode == "official";
            }
            else
            {
                // 没有 v2 marker（旧产物/刚打包）时，磁盘上到底是 official 还是 independent
                // 只能问转换器；先用 settings 占位，探测结果回来再纠正，避免显示与效果相反。
                var stored = NormalizeGuid(SettingsService.GetPrimarySkeletonModId());
                var current = Mod is null ? null : NormalizeGuid(Mod.Guid);
                _isPrimarySkeleton = stored is not null && stored == current;
                _ = ProbePrimaryStateAsync(directory, _detailRequestGeneration);
            }
        }
        else
        {
            _isPrimarySkeleton = false;
        }
        OnPropertyChanged(nameof(IsPrimarySkeleton));
        OnPropertyChanged(nameof(ShowPrimarySkeletonCard));
        OnPropertyChanged(nameof(CanTogglePrimarySkeleton));
        OnPropertyChanged(nameof(PrimarySkeletonSummary));
    }

    /// <summary>没有 marker 时向转换器确认真正生效的模式，仅用于纠正显示。</summary>
    private async Task ProbePrimaryStateAsync(string directory, int generation)
    {
        try
        {
            var result = await PrimarySkeletonService.ProbeAsync(directory, CancellationToken.None).ConfigureAwait(false);
            var actual = result.CurrentMode == "official";
            RunOnUiThread(() =>
            {
                if (_disposed || generation != _detailRequestGeneration || _primarySkeletonBusy) return;
                if (_isPrimarySkeleton == actual) return;
                _isPrimarySkeleton = actual;
                RaisePrimarySkeletonState();
            });
        }
        catch (Exception)
        {
            // 探测失败只影响显示精度：保留 settings 的结果，不打断详情页。
        }
    }

    private async Task TogglePrimarySkeletonAsync(bool enable, bool previous)
    {
        if (!TryGetCurrentNode(out var node) || !TryGetPrimaryCompanionDirectory(out var directory))
        {
            Revert(previous, "该 Mod 没有可切换的单骨架动画配套。");
            return;
        }

        var nodeId = NormalizeGuid(node.Id.Value.ToString("N"))!;
        var targetName = node.Metadata.Name;
        // 以磁盘状态为回滚基准：settings 可能因为打包/导入与 marker 脱节。
        var previousOnDisk = TryReadPrimaryMarkerMode(directory, out var diskMode)
            ? diskMode == "official"
            : previous;
        _primarySkeletonBusy = true;
        RaisePrimarySkeletonState();
        try
        {
            if (enable)
            {
                // 唯一主骨架按 marker 收敛：settings 为空或指向已删除节点时也要把旧的 official 降级，
                // 否则两个配套同时 official，表现就是开关与游戏里的路线相反。
                var demoted = new List<string>();
                foreach (var (otherNode, otherDirectory) in EnumerateCompanions())
                {
                    if (otherNode.Id == node.Id) continue;
                    if (!TryReadPrimaryMarkerMode(otherDirectory, out var otherMode) || otherMode != "official") continue;
                    if (!PrimarySkeletonService.IsCompanion(otherDirectory)) continue;
                    await PrimarySkeletonService.ApplyAsync(otherDirectory, "independent", CancellationToken.None).ConfigureAwait(false);
                    await SyncDeliveryAsync(otherDirectory).ConfigureAwait(false);
                    demoted.Add(otherNode.Metadata.Name);
                }

                var primaryResult = await PrimarySkeletonService.ApplyAsync(directory, "official", CancellationToken.None).ConfigureAwait(false);
                SettingsService.SetPrimarySkeletonModId(nodeId);
                // R18.1：official 只选择主路线 profile；采样 ID 始终使用独立命名空间。
                await SyncDeliveryAsync(directory).ConfigureAwait(false);
                var message = $"已设置主骨架：{targetName}；动画保持独立 ID，不覆盖原生动画。";
                if (primaryResult.MigrationApplied) message += " 已无损迁移旧的官方 ID 覆盖。";
                if (demoted.Count != 0) message += $"原主骨架 {string.Join("、", demoted)} 已取消主路线选择；动画 ID 保持独立。";
                RunOnUiThread(() => _notifications?.Show(message));
            }
            else
            {
                await PrimarySkeletonService.ApplyAsync(directory, "independent", CancellationToken.None).ConfigureAwait(false);
                if (NormalizeGuid(SettingsService.GetPrimarySkeletonModId()) == nodeId)
                    SettingsService.SetPrimarySkeletonModId(null);
                await SyncDeliveryAsync(directory).ConfigureAwait(false);
                RunOnUiThread(() => _notifications?.Show($"已取消主骨架：{targetName}；动画 ID 保持独立。"));
            }
            _isPrimarySkeleton = enable;
        }
        catch (Exception error)
        {
            Revert(previousOnDisk, $"主骨架切换失败：{error.Message}");
        }
        finally
        {
            _primarySkeletonBusy = false;
            // 回显以落盘的 marker 为准：即使转换器的结果与请求不同，也不能让开关再次和实际效果相反。
            if (TryGetPrimaryCompanionDirectory(out var currentDirectory)
                && TryReadPrimaryMarkerMode(currentDirectory, out var currentMode))
                _isPrimarySkeleton = currentMode == "official";
            RunOnUiThread(RaisePrimarySkeletonState);
        }
    }

    private async Task SyncDeliveryAsync(string companionDirectory)
    {
        try
        {
            var activeNodeIds = _profiles.ActiveProfile?.Entries.Select(entry => entry.NodeId).ToHashSet();
            await SkeletonR17DeliverySyncService.SyncAsync(_library, companionDirectory, CancellationToken.None,
                activeNodeIds).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            // 主路线已生效；配置同步失败只提示，不回滚选择或动画 ID。
            RunOnUiThread(() => _notifications?.Show(
                $"主路线选择已生效，但交付包配置同步失败：{error.Message}", NotificationLevel.Warning));
        }
    }

    private void Revert(bool previous, string error)
    {
        _isPrimarySkeleton = previous;
        RunOnUiThread(() =>
        {
            RaisePrimarySkeletonState();
            _notifications?.Show(error, NotificationLevel.Error);
        });
    }

    private void RaisePrimarySkeletonState()
    {
        OnPropertyChanged(nameof(IsPrimarySkeleton));
        OnPropertyChanged(nameof(ShowPrimarySkeletonToggle));
        OnPropertyChanged(nameof(CanTogglePrimarySkeleton));
        OnPropertyChanged(nameof(PrimarySkeletonSummary));
    }

    private bool TryGetPrimaryCompanionDirectory(out string directory)
    {
        directory = string.Empty;
        if (!TryGetCurrentNode(out var node)) return false;
        try
        {
            var candidate = IndependentSkeletonWorkflowService.DirectoryOf(_library, node);
            if (!PrimarySkeletonService.IsCompanion(candidate)) return false;
            directory = candidate;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private List<(ModNode OtherNode, string Directory)> EnumerateCompanions()
    {
        var result = new List<(ModNode, string)>();
        foreach (var node in _library.Snapshot.Nodes.Values)
        {
            try
            {
                var candidate = IndependentSkeletonWorkflowService.DirectoryOf(_library, node);
                if (PrimarySkeletonService.IsCompanion(candidate)) result.Add((node, candidate));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
            }
        }
        return result;
    }

    /// <summary>
    /// 读取动画配套落盘的 primary-skeleton.json。v2 之前或未切换过的配套没有 marker，
    /// 此时调用方回退到 settings 判断。
    /// </summary>
    private static bool TryReadPrimaryMarkerMode(string directory, out string mode)
    {
        mode = string.Empty;
        if (string.IsNullOrWhiteSpace(directory)) return false;
        var path = Path.Combine(directory, PrimarySkeletonMarker);
        try
        {
            if (!File.Exists(path)) return false;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (root.TryGetProperty("contract", out var contract)
                && !string.Equals(contract.GetString(), PrimarySkeletonContract, StringComparison.Ordinal))
                return false;
            if (!root.TryGetProperty("mode", out var value)) return false;
            var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (text is not ("official" or "independent")) return false;
            mode = text;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    private static string? NormalizeGuid(string? value)
        => Guid.TryParse(value, out var guid) ? guid.ToString("N") : null;
}
