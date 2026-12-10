using HD2ModCore.Application;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

// Purpose: Runs one serialized deployment lane with a resettable stability window and immediate flush support.
public sealed class ProfileDeploymentCoordinator : IProfileDeploymentCoordinator
{
	private readonly IModLibraryManager _libraryManager;
	private readonly IProfileApplyService _profileApplyService;
	private readonly IApplyExecutor _applyExecutor;
	private readonly StoragePaths _paths;
	private readonly Func<string?> _gameDataDirectoryProvider;
	private readonly IDeploymentDelay _delay;
	private readonly TimeSpan _bufferDuration;
	private readonly SemaphoreSlim _lane = new(1, 1);
	private readonly object _sync = new();
	private Task? _worker;
	private CancellationTokenSource? _bufferCancellation;
	private int _bulkUpdateDepth;
	private int _bulkFlushWaiters;
	private TaskCompletionSource? _bulkUpdateCompletion;
	private bool _bulkUpdateRequested;
	private bool _deactivationRequested;
	private bool _deploymentRequestedDuringDeactivation;
	private long _requestedRevision;
	private long _handledRevision;
	private DateTimeOffset? _bufferStartedUtc;
	private DateTimeOffset? _bufferEndsUtc;
	private ProfileDeploymentStatus _status = ProfileDeploymentStatus.Idle;

	public ProfileDeploymentCoordinator(
		IModLibraryManager libraryManager,
		IProfileApplyService profileApplyService,
		IApplyExecutor applyExecutor,
		StoragePaths paths,
		Func<string?> gameDataDirectoryProvider,
		IDeploymentDelay? delay = null,
		TimeSpan? bufferDuration = null)
	{
		_libraryManager = libraryManager ?? throw new ArgumentNullException(nameof(libraryManager));
		_profileApplyService = profileApplyService ?? throw new ArgumentNullException(nameof(profileApplyService));
		_applyExecutor = applyExecutor ?? throw new ArgumentNullException(nameof(applyExecutor));
		_paths = paths ?? throw new ArgumentNullException(nameof(paths));
		_gameDataDirectoryProvider = gameDataDirectoryProvider ?? throw new ArgumentNullException(nameof(gameDataDirectoryProvider));
		_delay = delay ?? new SystemDeploymentDelay();
		_bufferDuration = bufferDuration ?? TimeSpan.FromSeconds(2);
		if (_bufferDuration < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(bufferDuration));
	}

	public ProfileDeploymentStatus Status { get { lock (_sync) return _status; } }
	public event EventHandler<ProfileDeploymentStatus>? StatusChanged;

	public void NotifyActiveProfileChanged()
	{
		ProfileDeploymentStatus? waitingStatus = null;
		lock (_sync)
		{
			_requestedRevision++;
			if (_deactivationRequested)
			{
				_deploymentRequestedDuringDeactivation = true;
				return;
			}
			if (_bulkUpdateDepth > 0)
			{
				_bulkUpdateRequested = true;
				return;
			}
			waitingStatus = ArmStabilityWindowLocked();
			EnsureWorkerLocked();
		}
		if (waitingStatus is not null) SetStatus(waitingStatus);
	}

	public IDisposable BeginBulkUpdate()
	{
		lock (_sync)
		{
			if (_bulkUpdateDepth++ == 0)
			{
				_bulkUpdateCompletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
				_bulkUpdateRequested = _requestedRevision > _handledRevision;
				CancelStabilityWindowLocked();
			}
			return new BulkUpdateScope(this);
		}
	}

	private void EndBulkUpdate()
	{
		TaskCompletionSource? completion = null;
		ProfileDeploymentStatus? waitingStatus = null;
		lock (_sync)
		{
			if (_bulkUpdateDepth <= 0) throw new InvalidOperationException("没有正在进行的批量更新。");
			if (--_bulkUpdateDepth != 0) return;
			completion = _bulkUpdateCompletion;
			_bulkUpdateCompletion = null;
			var requested = _bulkUpdateRequested || _requestedRevision > _handledRevision;
			_bulkUpdateRequested = false;
			if (!_deactivationRequested && requested && _bulkFlushWaiters == 0)
			{
				waitingStatus = ArmStabilityWindowLocked();
				EnsureWorkerLocked();
			}
		}
		completion?.TrySetResult();
		if (waitingStatus is not null) SetStatus(waitingStatus);
	}

	private sealed class BulkUpdateScope : IDisposable
	{
		private ProfileDeploymentCoordinator? _owner;
		public BulkUpdateScope(ProfileDeploymentCoordinator owner) => _owner = owner;
		public void Dispose() => Interlocked.Exchange(ref _owner, null)?.EndBulkUpdate();
	}

	public async Task<ProfileDeploymentStatus> FlushAsync(CancellationToken cancellationToken = default)
	{
		while (true)
		{
			Task? bulkUpdate;
			Task worker;
			lock (_sync)
			{
				if (_bulkUpdateDepth > 0)
				{
					bulkUpdate = _bulkUpdateCompletion!.Task;
					worker = null!;
				}
				else
				{
					bulkUpdate = null;
					if (_deactivationRequested)
					{
						_deploymentRequestedDuringDeactivation = true;
						throw new InvalidOperationException("正在停用活动配置，无法立即部署。");
					}
					_requestedRevision++;
					CancelStabilityWindowLocked();
					EnsureWorkerLocked();
					worker = _worker!;
				}
			}
			if (bulkUpdate is not null)
			{
				lock (_sync) _bulkFlushWaiters++;
				var canceled = false;
				try
				{
					await bulkUpdate.WaitAsync(cancellationToken).ConfigureAwait(false);
				}
				catch
				{
					canceled = true;
					throw;
				}
				finally
				{
					ProfileDeploymentStatus? waitingStatus = null;
					lock (_sync)
					{
						_bulkFlushWaiters--;
						// A canceled immediate flush must not strand a notification that EndBulkUpdate
						// deliberately left for this waiter to deploy.
						if (canceled && _bulkUpdateDepth == 0 && !_deactivationRequested
							&& _requestedRevision > _handledRevision && (_worker is null || _worker.IsCompleted))
						{
							waitingStatus = ArmStabilityWindowLocked();
							EnsureWorkerLocked();
						}
					}
					if (waitingStatus is not null) SetStatus(waitingStatus);
				}
				continue;
			}
			await worker.WaitAsync(cancellationToken).ConfigureAwait(false);
			return Status;
		}
	}

	public async Task DeactivateAsync(CancellationToken cancellationToken = default)
	{
		long deactivationRevision = 0;
		while (true)
		{
			Task? bulkUpdate;
			lock (_sync)
			{
				if (_bulkUpdateDepth > 0) bulkUpdate = _bulkUpdateCompletion!.Task;
				else
				{
					bulkUpdate = null;
					_deactivationRequested = true;
					deactivationRevision = ++_requestedRevision;
					CancelStabilityWindowLocked();
				}
			}
			if (bulkUpdate is null) break;
			await bulkUpdate.WaitAsync(cancellationToken).ConfigureAwait(false);
		}

		Task? worker;
		lock (_sync)
		{
			worker = _worker;
		}
		if (worker is not null)
		{
			try { await worker.ConfigureAwait(false); } catch (OperationCanceledException) { }
		}
		await _lane.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			SetStatus(new ProfileDeploymentStatus(ProfileDeploymentStage.Deactivating, null, 0, null, null, "正在清理 Data 中的 Patch。", null));
			var gameData = _gameDataDirectoryProvider();
			if (string.IsNullOrWhiteSpace(gameData))
			{
				SetStatus(new ProfileDeploymentStatus(ProfileDeploymentStage.Failed, null, 0, null, null, "未设置游戏数据目录。", null));
				return;
			}
			var result = await _applyExecutor.DeactivateAsync(gameData, CancellationToken.None).ConfigureAwait(false);
			SetStatus(new ProfileDeploymentStatus(result.Success ? ProfileDeploymentStage.Completed : ProfileDeploymentStage.Failed, null, 0, null, null, result.Success ? "已停用活动配置并清理 Patch。" : "停用活动配置失败。", result));
		}
		finally
		{
			_lane.Release();
			ProfileDeploymentStatus? waitingStatus = null;
			lock (_sync)
			{
				_deactivationRequested = false;
				_handledRevision = Math.Max(_handledRevision, deactivationRevision);
				_worker = null;
				if (_deploymentRequestedDuringDeactivation || _requestedRevision > _handledRevision)
				{
					_deploymentRequestedDuringDeactivation = false;
					waitingStatus = ArmStabilityWindowLocked();
					EnsureWorkerLocked();
				}
			}
			if (waitingStatus is not null) SetStatus(waitingStatus);
		}
	}

	private async Task RunAsync()
	{
		await _lane.WaitAsync().ConfigureAwait(false);
		try
		{
			while (true)
			{
				long targetRevision;
				lock (_sync)
				{
					if (_deactivationRequested || _handledRevision == _requestedRevision) return;
					targetRevision = _requestedRevision;
				}

				await WaitForStableStateAsync(targetRevision).ConfigureAwait(false);
				lock (_sync)
				{
					if (_deactivationRequested || _bulkUpdateDepth > 0) continue;
					if (targetRevision != _requestedRevision) continue;
				}

				var snapshot = await _libraryManager.LoadOrCreateAsync().ConfigureAwait(false);
				var profile = snapshot.ActiveProfileId is { } activeId ? snapshot.Profiles.FirstOrDefault(item => item.Id == activeId) : null;
				if (profile is null)
				{
					lock (_sync) _handledRevision = targetRevision;
					SetStatus(ProfileDeploymentStatus.Idle);
					continue;
				}

				lock (_sync)
				{
					if (_deactivationRequested || _bulkUpdateDepth > 0) continue;
				}
				var gameData = _gameDataDirectoryProvider();
				if (string.IsNullOrWhiteSpace(gameData))
				{
					lock (_sync) _handledRevision = targetRevision;
					SetStatus(new ProfileDeploymentStatus(ProfileDeploymentStage.Failed, profile.Id, targetRevision, null, null, "未设置游戏数据目录。", null));
					continue;
				}

				// Reload immediately before planning so notifications never capture an obsolete profile snapshot.
				snapshot = await _libraryManager.LoadOrCreateAsync().ConfigureAwait(false);
				profile = snapshot.ActiveProfileId is { } latestActiveId ? snapshot.Profiles.FirstOrDefault(item => item.Id == latestActiveId) : null;
				if (profile is null)
				{
					lock (_sync) _handledRevision = targetRevision;
					SetStatus(ProfileDeploymentStatus.Idle);
					continue;
				}
				SetStatus(new ProfileDeploymentStatus(ProfileDeploymentStage.Deploying, profile.Id, targetRevision, null, null, "正在部署最新活动配置。", null));
				ApplyResult result;
				try
				{
					result = await ApplyWithFreshSnapshotRetryAsync(profile, snapshot, gameData).ConfigureAwait(false);
				}
				catch (Exception exception)
				{
					var issue = new CoreIssue(CoreIssueSeverity.Error, "DeploymentUnhandledException", exception.Message, ExceptionMessage: exception.ToString());
					var failure = new ApplyResult(false, Array.Empty<ApplyOperationResult>(), null, [issue]);
					SetStatus(new ProfileDeploymentStatus(ProfileDeploymentStage.Failed, profile.Id, targetRevision, null, null, FormatFailureMessage("活动配置部署发生未处理异常", failure), failure));
					lock (_sync) _handledRevision = targetRevision;
					continue;
				}
				lock (_sync) _handledRevision = targetRevision;
				SetStatus(new ProfileDeploymentStatus(result.Success ? ProfileDeploymentStage.Completed : ProfileDeploymentStage.Failed, profile.Id, targetRevision, null, null, result.Success ? FormatSuccessMessage(result) : FormatFailureMessage("活动配置部署失败", result), result));
			}
		}
		finally
		{
			_lane.Release();
			lock (_sync)
			{
				if (!_deactivationRequested) _worker = null;
			}
		}
	}

	private async Task<ApplyResult> ApplyWithFreshSnapshotRetryAsync(Profile profile, LibrarySnapshot snapshot, string gameData)
	{
		var result = await _profileApplyService.ApplyAsync(
			profile,
			snapshot,
			_paths.ModsDirectory,
			gameData,
			CancellationToken.None).ConfigureAwait(false);
		if (!IsFileFactsInvalidated(result)) return result;

		// A content commit can invalidate a snapshot-wide FileFacts production
		// while deployment is preparing. Reload both the library snapshot and the
		// active profile before retrying so all derived products use one generation.
		var latest = await _libraryManager.LoadOrCreateAsync().ConfigureAwait(false);
		var latestProfile = latest.ActiveProfileId is { } latestActiveId
			? latest.Profiles.FirstOrDefault(item => item.Id == latestActiveId)
			: null;
		if (latestProfile is null) return result;
		return await _profileApplyService.ApplyAsync(
			latestProfile,
			latest,
			_paths.ModsDirectory,
			gameData,
			CancellationToken.None).ConfigureAwait(false);
	}

	private static bool IsFileFactsInvalidated(ApplyResult result)
		=> result.Issues.Any(issue => string.Equals(issue.Code, "FileFactsInvalidated", StringComparison.Ordinal));

	private async Task WaitForStableStateAsync(long targetRevision)
	{
		while (true)
		{
			DateTimeOffset? endsUtc;
			CancellationToken token;
			Task? bulkUpdate;
			lock (_sync)
			{
				if (_deactivationRequested || targetRevision != _requestedRevision) return;
				if (_bulkUpdateDepth > 0)
				{
					bulkUpdate = _bulkUpdateCompletion!.Task;
					endsUtc = null;
					token = CancellationToken.None;
				}
				else
				{
					bulkUpdate = null;
					endsUtc = _bufferEndsUtc;
					token = _bufferCancellation?.Token ?? CancellationToken.None;
				}
			}

			if (bulkUpdate is not null)
			{
				await bulkUpdate.ConfigureAwait(false);
				continue;
			}
			if (endsUtc is null || endsUtc <= _delay.UtcNow) return;
			try
			{
				await _delay.DelayAsync(endsUtc.Value - _delay.UtcNow, token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				// A later mutation or FlushAsync reset the stability window.
			}
		}
	}

	private ProfileDeploymentStatus ArmStabilityWindowLocked()
	{
		CancelStabilityWindowLocked();
		_bufferStartedUtc = _delay.UtcNow;
		_bufferEndsUtc = _bufferStartedUtc.Value + _bufferDuration;
		_bufferCancellation = new CancellationTokenSource();
		return new ProfileDeploymentStatus(
			ProfileDeploymentStage.WaitingForStableState,
			null,
			_requestedRevision,
			_bufferStartedUtc,
			_bufferEndsUtc,
			"正在等待配置变更稳定。",
			null);
	}

	private void CancelStabilityWindowLocked()
	{
		_bufferCancellation?.Cancel();
		_bufferCancellation?.Dispose();
		_bufferCancellation = null;
		_bufferStartedUtc = null;
		_bufferEndsUtc = null;
	}

	private void EnsureWorkerLocked()
	{
		if (_worker is null || _worker.IsCompleted) _worker = RunAsync();
	}

	private void SetStatus(ProfileDeploymentStatus status)
	{
		lock (_sync) _status = status;
		StatusChanged?.Invoke(this, status);
	}

	private static string FormatFailureMessage(string prefix, ApplyResult result)
		=> DeploymentFailureSummary.Format(prefix, result.Issues);

	// 成功也要把 Warning 说出来：某套模型因为目标不对没接上时，用户只在日志里看到
	// "已部署"会以为是好的，进游戏才发现没有模型。
	private static string FormatSuccessMessage(ApplyResult result)
	{
		var warnings = result.Issues
			.Where(issue => issue.Severity != CoreIssueSeverity.Error)
			.Select(issue => issue.Message)
			.Distinct(StringComparer.Ordinal)
			.ToArray();
		return warnings.Length == 0 ? "活动配置已部署。" : $"活动配置已部署；{string.Join("；", warnings)}";
	}

	public async ValueTask DisposeAsync()
	{
		Task? worker;
		lock (_sync)
		{
			_deactivationRequested = true;
			CancelStabilityWindowLocked();
			_bulkUpdateCompletion?.TrySetResult();
			_bulkUpdateCompletion = null;
			worker = _worker;
		}
		if (worker is not null)
		{
			try { await worker.ConfigureAwait(false); } catch (OperationCanceledException) { }
		}
		_bufferCancellation?.Dispose();
		_lane.Dispose();
	}
}
