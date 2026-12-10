using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services
{
    // 作用：为 Manager 暴露基于 HD2ModCore Profile 语义的配置服务。
    public sealed class ProfileService
    {
        private readonly HD2ModCore.Application.IModLibraryManager _manager;
        private LibrarySnapshot _snapshot;
        private Dictionary<string, ProfileId> _profileIds = new(StringComparer.OrdinalIgnoreCase);
        private string? _selectedProfileName;
        private long _stateVersion;
        private readonly SemaphoreSlim _writeGate = new(1, 1);

        public ProfileService(string profilesPath)
        {
            var paths = SettingsService.CreateStoragePaths();
            _manager = CoreServices.CreateModLibraryManager(paths);
            _snapshot = EmptySnapshot();
        }

        public LibrarySnapshot Snapshot => _snapshot;
        public IReadOnlyList<Profile> Profiles => _snapshot.Profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        public string? SelectedKey => _selectedProfileName;
        public Profile? SelectedProfile => SelectedProfileId is ProfileId id ? _snapshot.Profiles.FirstOrDefault(p => p.Id == id) : null;
        public ProfileId? SelectedProfileId => !string.IsNullOrWhiteSpace(_selectedProfileName) && _profileIds.TryGetValue(_selectedProfileName, out var id) ? id : null;
        public string? ActiveKey => ActiveProfile?.Name;
        public Profile? ActiveProfile => _snapshot.ActiveProfileId is ProfileId id ? _snapshot.Profiles.FirstOrDefault(p => p.Id == id) : null;
        public Profile? ActiveCoreProfile => ActiveProfile;
        public ProfileId? ActiveProfileId => _snapshot.ActiveProfileId;
        public event EventHandler? ActiveProfileDeploymentRequired;
        public event EventHandler? ActiveProfileDeactivationRequired;
        public event EventHandler? Changed;

        /// <summary>
        /// 等待一次活动配置部署真正跑完。管理器启动时把它接到部署协调器的 FlushAsync 上；
        /// 没有接线时返回 null —— 调用方据此知道自己拿不到部署结果。
        /// </summary>
        public Func<CancellationToken, Task<ProfileDeploymentStatus?>>? DeploymentWaiter { get; set; }

        public void RequestActiveProfileDeployment() => ActiveProfileDeploymentRequired?.Invoke(this, EventArgs.Empty);

        /// <summary>
        /// 请求一次部署并等它跑完，返回最终状态。没接线时只请求不等待。
        /// 上传动画这类"提交后必须让游戏目录真的变"的场景要用它：只发事件的话，
        /// 部署失败（跨卷、权限不足）用户完全看不到，只会以为"上传成功但没生效"。
        /// </summary>
        public async Task<ProfileDeploymentStatus?> RequestActiveProfileDeploymentAsync(CancellationToken cancellationToken = default)
        {
            RequestActiveProfileDeployment();
            var waiter = DeploymentWaiter;
            if (waiter is null) return null;
            try
            {
                return await waiter(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception error)
            {
                LogService.Warn("等待活动配置部署失败：" + error.Message);
                return null;
            }
        }

        public void Load()
        {
            _writeGate.Wait();
            try
            {
                _snapshot = _manager.LoadOrCreateAsync().AsTask().GetAwaiter().GetResult();
                RebuildIndex();
            }
            finally { _writeGate.Release(); }
        }

        public async Task LoadAsync(CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
            var loadVersion = Volatile.Read(ref _stateVersion);
            var snapshot = await _manager.LoadOrCreateAsync(cancellationToken).ConfigureAwait(false);
            if (loadVersion != Volatile.Read(ref _stateVersion))
            {
                LogService.Info("跳过过期的后台配置加载结果：用户操作已先行提交。");
                return;
            }

            _snapshot = snapshot;
            RebuildIndex();
            }
            finally { _writeGate.Release(); }
        }

        public void ReloadFromLibrary()
        {
            Load();
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public async Task ReloadFromLibraryAsync(CancellationToken cancellationToken = default)
        {
            await LoadAsync(cancellationToken).ConfigureAwait(false);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        public IReadOnlyList<Profile> All() => Profiles;

        public string CreateNew(string? requestedName = null)
        {
            _writeGate.Wait();
            try
            {
            var name = CreateUniqueName(requestedName);
            var profile = new Profile(ProfileId.New(), name, DateTimeOffset.UtcNow, null, Array.Empty<ProfileEntry>());
            _snapshot = _manager.UpsertProfileAsync(profile).AsTask().GetAwaiter().GetResult();
            Interlocked.Increment(ref _stateVersion);
            _selectedProfileName = name;
            SettingsService.SetSelectedProfileKey(_selectedProfileName);
            RebuildIndex();
            Changed?.Invoke(this, EventArgs.Empty);
            return name;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<string> CreateNewAsync(string? requestedName = null, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var name = CreateUniqueName(requestedName);
                var profile = new Profile(ProfileId.New(), name, DateTimeOffset.UtcNow, null, Array.Empty<ProfileEntry>());
                _snapshot = await _manager.UpsertProfileAsync(profile, cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _stateVersion);
                _selectedProfileName = name;
                SettingsService.SetSelectedProfileKey(_selectedProfileName);
                RebuildIndex();
                Changed?.Invoke(this, EventArgs.Empty);
                return name;
            }
            finally { _writeGate.Release(); }
        }

        public bool Remove(string name)
        {
            _writeGate.Wait();
            try
            {
            if (!_profileIds.TryGetValue(name, out var id)) return false;
            _snapshot = _manager.DeleteProfileAsync(id).AsTask().GetAwaiter().GetResult();
            Interlocked.Increment(ref _stateVersion);
            if (string.Equals(_selectedProfileName, name, StringComparison.OrdinalIgnoreCase))
            {
                _selectedProfileName = _snapshot.Profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.Name;
                SettingsService.SetSelectedProfileKey(_selectedProfileName);
            }
            RebuildIndex();
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<bool> RemoveAsync(string name, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_profileIds.TryGetValue(name, out var id)) return false;
                _snapshot = await _manager.DeleteProfileAsync(id, cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _stateVersion);
                if (string.Equals(_selectedProfileName, name, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedProfileName = _snapshot.Profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault()?.Name;
                    SettingsService.SetSelectedProfileKey(_selectedProfileName);
                }
                RebuildIndex();
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }
            finally { _writeGate.Release(); }
        }

        public void Select(string name)
        {
            if (_profileIds.ContainsKey(name))
            {
                _selectedProfileName = name;
                SettingsService.SetSelectedProfileKey(name);
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }

        public bool ActivateSelected()
        {
            return Task.Run(() => ActivateSelectedAsync()).GetAwaiter().GetResult();
        }

        public Task<bool> ActivateSelectedAsync(CancellationToken cancellationToken = default)
            => SelectedProfileId is ProfileId profileId
                ? ActivateAsync(profileId, cancellationToken)
                : Task.FromResult(false);

        internal async Task<bool> ActivateAsync(ProfileId profileId, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_snapshot.Profiles.All(profile => profile.Id != profileId)) return false;
                _snapshot = await _manager.SetActiveProfileAsync(profileId, cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _stateVersion);
                ActiveProfileDeploymentRequired?.Invoke(this, EventArgs.Empty);
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }
            finally { _writeGate.Release(); }
        }

        public bool DisableActive()
        {
            return Task.Run(() => DisableActiveAsync()).GetAwaiter().GetResult();
        }

        public async Task<bool> DisableActiveAsync(CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_snapshot.ActiveProfileId is null) return false;
                _snapshot = await _manager.SetActiveProfileAsync(null, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _stateVersion);
            ActiveProfileDeactivationRequired?.Invoke(this, EventArgs.Empty);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
            }
            finally { _writeGate.Release(); }
        }

        public bool Rename(string oldName, string newName)
        {
            return Task.Run(() => RenameAsync(oldName, newName)).GetAwaiter().GetResult();
        }

        public async Task<bool> RenameAsync(string oldName, string newName, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName)) return false;
                if (!_profileIds.TryGetValue(oldName, out var id)) return false;
                try
                {
                    _snapshot = await _manager.RenameProfileAsync(id, newName, cancellationToken).ConfigureAwait(false);
                    Interlocked.Increment(ref _stateVersion);
                }
                catch
                {
                    return false;
                }

                var normalized = newName.Trim();
                if (string.Equals(_selectedProfileName, oldName, StringComparison.OrdinalIgnoreCase))
                {
                    _selectedProfileName = normalized;
                    SettingsService.SetSelectedProfileKey(normalized);
                }
                RebuildIndex();
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }
            finally { _writeGate.Release(); }
        }

        public bool AddModToSelected(string nodeGuid)
        {
            _writeGate.Wait();
            try
            {
            if (SelectedProfileId is not ProfileId profileId || !TryParseNodeId(nodeGuid, out var nodeId)) return false;
            _snapshot = _manager.AddProfileEntryAsync(profileId, nodeId).AsTask().GetAwaiter().GetResult();
            Interlocked.Increment(ref _stateVersion);
            RebuildIndex();
            NotifyIfActive(profileId);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<bool> AddModToSelectedAsync(string nodeGuid, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
            if (SelectedProfileId is not ProfileId profileId || !TryParseNodeId(nodeGuid, out var nodeId)) return false;
            var operationVersion = Interlocked.Increment(ref _stateVersion);
            var snapshot = await Task.Run(
                () => _manager.AddProfileEntryAsync(profileId, nodeId, cancellationToken).AsTask(),
                cancellationToken).ConfigureAwait(false);
            // 提交内存快照必须在写门内直接完成；绝不能在持门时等待 UI Dispatcher。
            ApplyAddedProfileSnapshot(snapshot, profileId, operationVersion);
            return true;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<int> AddModsToSelectedAsync(IReadOnlyList<string> nodeGuids, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(nodeGuids);
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (SelectedProfileId is not ProfileId profileId) return 0;
                var nodeIds = nodeGuids
                    .Select(guid => TryParseNodeId(guid, out var nodeId) ? (ModNodeId?)nodeId : null)
                    .Where(nodeId => nodeId.HasValue)
                    .Select(nodeId => nodeId!.Value)
                    .Distinct()
                    .ToArray();
                if (nodeIds.Length == 0) return 0;

                var existing = _snapshot.Profiles.FirstOrDefault(profile => profile.Id == profileId)?.Entries
                    .Select(entry => entry.NodeId)
                    .ToHashSet() ?? [];
                var added = nodeIds.Count(nodeId => !existing.Contains(nodeId));
                if (added == 0) return 0;

                var operationVersion = Interlocked.Increment(ref _stateVersion);
                var snapshot = await _manager.AddProfileEntriesAsync(profileId, nodeIds, cancellationToken).ConfigureAwait(false);
                ApplyAddedProfileSnapshot(snapshot, profileId, operationVersion);
                return added;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<int> AddModsToActiveAsync(IReadOnlyList<string> nodeGuids, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(nodeGuids);
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_snapshot.ActiveProfileId is not ProfileId profileId) return 0;
                var nodeIds = nodeGuids
                    .Select(guid => TryParseNodeId(guid, out var nodeId) ? (ModNodeId?)nodeId : null)
                    .Where(nodeId => nodeId.HasValue)
                    .Select(nodeId => nodeId!.Value)
                    .Distinct()
                    .ToArray();
                if (nodeIds.Length == 0) return 0;
                var existing = _snapshot.Profiles.FirstOrDefault(profile => profile.Id == profileId)?.Entries.Select(entry => entry.NodeId).ToHashSet() ?? [];
                var added = nodeIds.Count(nodeId => !existing.Contains(nodeId));
                if (added == 0) return 0;
                var operationVersion = Interlocked.Increment(ref _stateVersion);
                var snapshot = await _manager.AddProfileEntriesAsync(profileId, nodeIds, cancellationToken).ConfigureAwait(false);
                ApplyAddedProfileSnapshot(snapshot, profileId, operationVersion);
                return added;
            }
            finally { _writeGate.Release(); }
        }

        public bool RemoveModFromSelected(string nodeGuid)
        {
            _writeGate.Wait();
            try
            {
            if (SelectedProfileId is not ProfileId profileId || !TryParseNodeId(nodeGuid, out var nodeId)) return false;
            _snapshot = _manager.RemoveProfileEntryAsync(profileId, nodeId).AsTask().GetAwaiter().GetResult();
            Interlocked.Increment(ref _stateVersion);
            RebuildIndex();
            NotifyIfActive(profileId);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<bool> RemoveModFromSelectedAsync(string nodeGuid, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
            if (SelectedProfileId is not ProfileId profileId || !TryParseNodeId(nodeGuid, out var nodeId)) return false;
            var operationVersion = Interlocked.Increment(ref _stateVersion);
            var snapshot = await Task.Run(
                () => _manager.RemoveProfileEntryAsync(profileId, nodeId, cancellationToken).AsTask(),
                cancellationToken).ConfigureAwait(false);
            ApplyAddedProfileSnapshot(snapshot, profileId, operationVersion);
            return true;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<int> RemoveModsFromSelectedAsync(IReadOnlyList<string> nodeGuids, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(nodeGuids);
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
            if (nodeGuids.Count == 0 || SelectedProfileId is not ProfileId profileId) return 0;
            var ids = nodeGuids.Where(guid => TryParseNodeId(guid, out _)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ids.Count == 0) return 0;
            var nodeIds = ids.Select(guid => TryParseNodeId(guid, out var nodeId) ? nodeId : default).ToArray();
            var existing = _snapshot.Profiles.FirstOrDefault(profile => profile.Id == profileId)?.Entries
                .Select(entry => entry.NodeId)
                .ToHashSet() ?? [];
            var removed = nodeIds.Count(existing.Contains);
            if (removed == 0) return 0;
            var operationVersion = Interlocked.Increment(ref _stateVersion);
            var snapshot = await _manager.RemoveProfileEntriesAsync(profileId, nodeIds, cancellationToken).ConfigureAwait(false);

            Action apply = () =>
            {
                if (operationVersion != Volatile.Read(ref _stateVersion)) return;
                _snapshot = snapshot;
                RebuildIndex();
                NotifyIfActive(profileId);
                Changed?.Invoke(this, EventArgs.Empty);
            };
            // 写门内完成快照提交，不把 Dispatcher 当作提交锁的一部分。
            apply();
            return removed;
            }
            finally { _writeGate.Release(); }
        }

        public bool MoveModInSelected(string nodeGuid, int direction)
        {
            return Task.Run(() => MoveModInSelectedAsync(nodeGuid, direction)).GetAwaiter().GetResult();
        }

        public async Task<bool> MoveModInSelectedAsync(string nodeGuid, int direction, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (SelectedProfileId is not ProfileId profileId || !TryParseNodeId(nodeGuid, out var nodeId)) return false;
                _snapshot = await _manager.MoveProfileEntryAsync(profileId, nodeId, direction, cancellationToken).ConfigureAwait(false);
            Interlocked.Increment(ref _stateVersion);
            RebuildIndex();
            NotifyIfActive(profileId);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
            }
            finally { _writeGate.Release(); }
        }

        // Purpose: Apply a complete ordered Profile membership atomically.
        public bool ReplaceSelectedEntries(IReadOnlyList<string> nodeGuids)
        {
            _writeGate.Wait();
            try
            {
                if (SelectedProfileId is not ProfileId profileId) return false;
                var ids = nodeGuids.Select(guid => TryParseNodeId(guid, out var nodeId) ? (ModNodeId?)nodeId : null).Where(id => id.HasValue).Select(id => id!.Value).ToList();
                var profile = _snapshot.Profiles.FirstOrDefault(item => item.Id == profileId);
                if (profile is null) return false;
                var entries = ids.Select((id, index) =>
                {
                    var existing = profile.Entries.FirstOrDefault(entry => entry.NodeId == id);
                    return existing is null ? new ProfileEntry(id, index) : existing with { LoadOrder = index };
                }).ToList();
                _snapshot = _manager.UpsertProfileAsync(profile with { Entries = entries, ModifiedUtc = DateTimeOffset.UtcNow, Revision = checked(profile.Revision + 1) }).AsTask().GetAwaiter().GetResult();
                Interlocked.Increment(ref _stateVersion);
                RebuildIndex();
                NotifyIfActive(profileId);
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }
            finally { _writeGate.Release(); }
        }

        public async Task<bool> ReplaceSelectedEntriesAsync(IReadOnlyList<string> nodeGuids, CancellationToken cancellationToken = default)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (SelectedProfileId is not ProfileId profileId) return false;
                var ids = nodeGuids.Select(guid => TryParseNodeId(guid, out var nodeId) ? (ModNodeId?)nodeId : null).Where(id => id.HasValue).Select(id => id!.Value).ToList();
                var profile = _snapshot.Profiles.FirstOrDefault(item => item.Id == profileId);
                if (profile is null) return false;
                var entries = ids.Select((id, index) =>
                {
                    var existing = profile.Entries.FirstOrDefault(entry => entry.NodeId == id);
                    return existing is null ? new ProfileEntry(id, index) : existing with { LoadOrder = index };
                }).ToList();
                _snapshot = await _manager.UpsertProfileAsync(profile with { Entries = entries, ModifiedUtc = DateTimeOffset.UtcNow, Revision = checked(profile.Revision + 1) }, cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _stateVersion);
                RebuildIndex();
                NotifyIfActive(profileId);
                Changed?.Invoke(this, EventArgs.Empty);
                return true;
            }
            finally { _writeGate.Release(); }
        }

        /// <summary>Replace only this model's stale companion references; one compatible writer wins. No automatic deployment.</summary>
        public async Task SynchronizeIndependentCompanionAsync(string modelGuid, string companionGuid,
            IReadOnlyList<string> staleCompanionGuids, bool addToSelectedIfModelEnabled = false, CancellationToken cancellationToken = default)
        {
            if (!TryParseNodeId(modelGuid, out var modelId) || !TryParseNodeId(companionGuid, out var companionId))
                throw new ArgumentException("独立骨架来源/配套节点 ID 无效。");
            var stale = staleCompanionGuids.Select(value => TryParseNodeId(value, out var id) ? (ModNodeId?)id : null)
                .Where(id => id.HasValue && id.Value != companionId).Select(id => id!.Value).ToHashSet();
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var changed = false;
                foreach (var profileId in _snapshot.Profiles.Select(profile => profile.Id).ToArray())
                {
                    var profile = _snapshot.Profiles.First(profile => profile.Id == profileId);
                    var ordered = GetSortedEntries(profile);
                    var linked = ordered.Any(entry => entry.NodeId == companionId || stale.Contains(entry.NodeId));
                    var requested = addToSelectedIfModelEnabled && SelectedProfileId == profileId && ordered.Any(entry => entry.NodeId == modelId);
                    if (!linked && !requested) continue;
                    var companionAlreadyPresent = ordered.Any(entry => entry.NodeId == companionId);
                    var entries = new List<ProfileEntry>();
                    var companionKept = false;
                    foreach (var entry in ordered)
                    {
                        if (stale.Contains(entry.NodeId))
                        {
                            // Replace the first stale slot only when the current companion is absent.
                            // If both exist, remove stale references without moving the current entry.
                            if (!companionAlreadyPresent && !companionKept)
                            {
                                entries.Add(entry with { NodeId = companionId });
                                companionKept = true;
                            }
                            continue;
                        }
                        if (entry.NodeId == companionId) companionKept = true;
                        entries.Add(entry);
                    }
                    if (!companionKept && requested)
                    {
                        entries.Add(new ProfileEntry(companionId, entries.Count));
                        companionKept = true;
                    }
                    if (ordered.Select(entry => entry.NodeId).SequenceEqual(entries.Select(entry => entry.NodeId))) continue;
                    entries = entries.Select((entry, index) => entry with { LoadOrder = index }).ToList();
                    if (ordered.Select(entry => entry.NodeId).SequenceEqual(entries.Select(entry => entry.NodeId))) continue;
                    _snapshot = await _manager.UpsertProfileAsync(profile with { Entries = entries, ModifiedUtc = DateTimeOffset.UtcNow,
                        Revision = checked(profile.Revision + 1) }, cancellationToken).ConfigureAwait(false);
                    changed = true;
                }
                if (changed)
                {
                    Interlocked.Increment(ref _stateVersion); RebuildIndex();
                    Changed?.Invoke(this, EventArgs.Empty);
                    // Keep deployment pending until the user applies. Files/profile must finish as one update first.
                }
            }
            finally { _writeGate.Release(); }
        }

        /// <summary>
        /// 把一个成员放到另一个成员**之后**，并重排 LoadOrder。
        /// <para>
        /// 为什么要"紧跟在后面"：部署时同一 archive 里的 patch 序号是按配置页顺序连续分配的
        /// （见 <c>ApplyPlanner</c>），排在后面的成员拿到更大的序号、也就是更晚生效。
        /// 「单骨架动画附加」必须排在基础配套之后，它覆盖的才是基础那批动画。
        /// </para>
        /// <para>
        /// 锚点不在某个配置页里，就不在那个配置页放它；同时那里已有的同一个成员会被摘掉——
        /// 附加条目离开它的基础配套就没有意义，留着只会覆盖一套不存在的动画。
        /// </para>
        /// </summary>
        public async Task<bool> PlaceEntryAfterAsync(string anchorNodeGuid, string nodeGuid,
            CancellationToken cancellationToken = default)
        {
            if (!TryParseNodeId(anchorNodeGuid, out var anchorId) || !TryParseNodeId(nodeGuid, out var nodeId))
                throw new ArgumentException("附加条目的节点 ID 无效。");
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // 事务要基于最新的持久快照：配置页服务与库服务各自持有内存快照，
                // 直接用内存里的那份会把别人刚提交的配置页改动覆盖掉。
                var snapshot = await _manager.LoadOrCreateAsync(cancellationToken).ConfigureAwait(false);
                var changed = false;
                foreach (var profile in snapshot.Profiles)
                {
                    var ordered = profile.Entries.OrderBy(entry => entry.LoadOrder).ThenBy(entry => entry.AddedUtc).ToList();
                    var entries = ordered.Where(entry => entry.NodeId != nodeId).ToList();
                    var anchorIndex = entries.FindIndex(entry => entry.NodeId == anchorId);
                    if (anchorIndex >= 0)
                        entries.Insert(anchorIndex + 1, new ProfileEntry(nodeId, anchorIndex + 1));
                    var renumbered = entries.Select((entry, index) => entry with { LoadOrder = index }).ToList();
                    if (renumbered.Select(entry => entry.NodeId).SequenceEqual(ordered.Select(entry => entry.NodeId)))
                        continue;
                    _snapshot = await _manager.UpsertProfileAsync(profile with
                    {
                        Entries = renumbered,
                        ModifiedUtc = DateTimeOffset.UtcNow,
                        Revision = checked(profile.Revision + 1),
                    }, cancellationToken).ConfigureAwait(false);
                    changed = true;
                }
                if (changed)
                {
                    Interlocked.Increment(ref _stateVersion);
                    RebuildIndex();
                    Changed?.Invoke(this, EventArgs.Empty);
                }
                return changed;
            }
            finally { _writeGate.Release(); }
        }

        /// <summary>把一个成员从**所有**配置页里摘掉（写回动画文件时撤销高位覆盖条目）。</summary>
        public async Task<bool> RemoveEntryFromAllProfilesAsync(string nodeGuid,
            CancellationToken cancellationToken = default)
        {
            if (!TryParseNodeId(nodeGuid, out var nodeId)) throw new ArgumentException("节点 ID 无效。");
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var snapshot = await _manager.LoadOrCreateAsync(cancellationToken).ConfigureAwait(false);
                var changed = false;
                foreach (var profile in snapshot.Profiles)
                {
                    var ordered = profile.Entries.OrderBy(entry => entry.LoadOrder).ThenBy(entry => entry.AddedUtc).ToList();
                    if (!ordered.Any(entry => entry.NodeId == nodeId)) continue;
                    var renumbered = ordered.Where(entry => entry.NodeId != nodeId)
                        .Select((entry, index) => entry with { LoadOrder = index }).ToList();
                    _snapshot = await _manager.UpsertProfileAsync(profile with
                    {
                        Entries = renumbered,
                        ModifiedUtc = DateTimeOffset.UtcNow,
                        Revision = checked(profile.Revision + 1),
                    }, cancellationToken).ConfigureAwait(false);
                    changed = true;
                }
                if (changed)
                {
                    Interlocked.Increment(ref _stateVersion);
                    RebuildIndex();
                    Changed?.Invoke(this, EventArgs.Empty);
                }
                return changed;
            }
            finally { _writeGate.Release(); }
        }

        public IReadOnlyList<ProfileEntry> GetSortedEntries(Profile profile)
        {
            return profile.Entries.OrderBy(e => e.LoadOrder).ThenBy(e => e.AddedUtc).ToList();
        }

        private void RebuildIndex()
        {
            var rebuilt = new Dictionary<string, ProfileId>(StringComparer.OrdinalIgnoreCase);
            foreach (var profile in _snapshot.Profiles.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            {
                rebuilt[profile.Name] = profile.Id;
            }

            var persisted = SettingsService.GetSelectedProfileKey();
            if (!string.IsNullOrWhiteSpace(persisted) && rebuilt.ContainsKey(persisted))
            {
                _selectedProfileName = persisted;
            }
            else if (_selectedProfileName == null || !rebuilt.ContainsKey(_selectedProfileName))
            {
                _selectedProfileName = rebuilt.Keys.FirstOrDefault();
                SettingsService.SetSelectedProfileKey(_selectedProfileName);
            }
            Volatile.Write(ref _profileIds, rebuilt);
        }

        public void NotifyActiveModContentChanged()
        {
            if (_snapshot.ActiveProfileId is not null)
            {
                ActiveProfileDeploymentRequired?.Invoke(this, EventArgs.Empty);
            }
        }

        private void NotifyIfActive(ProfileId profileId)
        {
            if (_snapshot.ActiveProfileId == profileId)
            {
                ActiveProfileDeploymentRequired?.Invoke(this, EventArgs.Empty);
            }
        }

        private string CreateUniqueName(string? requestedName)
        {
            var baseName = string.IsNullOrWhiteSpace(requestedName) ? "Profile" : requestedName.Trim();
            if (!_profileIds.ContainsKey(baseName)) return baseName;

            var index = 2;
            string candidate;
            do
            {
                candidate = $"{baseName} {index}";
                index++;
            }
            while (_profileIds.ContainsKey(candidate));
            return candidate;
        }

        private static bool TryParseNodeId(string nodeGuid, out ModNodeId nodeId)
        {
            if (Guid.TryParse(nodeGuid, out var guid))
            {
                nodeId = new ModNodeId(guid);
                return true;
            }

            nodeId = default;
            return false;
        }

        private static LibrarySnapshot EmptySnapshot() => new(
            Version: 1,
            SavedUtc: DateTimeOffset.UtcNow,
            Nodes: new Dictionary<ModNodeId, ModNode>(),
            Profiles: Array.Empty<Profile>());

        private void ApplyAddedProfileSnapshot(LibrarySnapshot snapshot, ProfileId profileId, long operationVersion)
        {
            if (operationVersion != Volatile.Read(ref _stateVersion)) return;
            _snapshot = snapshot;
            RebuildIndex();
            NotifyIfActive(profileId);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
