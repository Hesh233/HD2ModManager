using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;

namespace HD2ModManager.Services
{
    // 用户自建的分类：Id 稳定不变，Name 可改。
    public sealed record CustomCategoryRecord(string Id, string Name);

    public static class SettingsService
    {
        private static readonly string SettingsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
        private static readonly object SettingsGate = new();
        private static SettingsModel? _cachedSettings;
        private static Task _pendingSave = Task.CompletedTask;

        private class SettingsModel
        {
            public string? Language { get; set; }
            public string? SelectedProfileKey { get; set; }
            public string? ModLibraryFolder { get; set; }
            public string? GameDataFolder { get; set; }
            public bool AutoUpdateAssetMetadata { get; set; } = false;
            public string? AssetMetadataRepository { get; set; }
            public DateTime? LastAssetMetadataCheckUtc { get; set; }
            public int AssetMetadataCheckIntervalHours { get; set; } = 24;
            public bool AutoCheckGameDataIndex { get; set; } = true;
            public DateTime? LastGameDataIndexCheckUtc { get; set; }
            public int GameDataIndexCheckIntervalHours { get; set; } = 24;
            public bool AutoImportToActiveProfile { get; set; } = true;
            // 是否在输入倍率时打开「倍率视界」对比窗口（左：按倍率实时渲染的输入模型；右：固定大小的 B-01 护甲静态参考图）。
            // 默认开启，导入时可用倍率视界对比；读取旧配置缺字段时按开启处理。
            public bool EnableScaleVisionCompare { get; set; } = true;
            // 全局唯一主骨架（单骨架动画 Mod 的 Guid）。缺失/空字符串表示没有设置主骨架。
            public string? PrimarySkeletonModId { get; set; }
            // 缺失字段的旧设置也按开启处理；读取不会自动改写 settings.json。
            public bool AskToInstallSkeletonAnimation { get; set; } = true;
            // 双骨架已弃用（2026-11-24）：字段仅保留，用于读取并原样写回老 settings.json，
            // 不再影响任何界面或转换行为。新代码请勿再引用。
            public bool EnableDualSkeletonAnimationVersion { get; set; } = false;
            // Patch 骨架转换开关。可空以区分「从没设过」与「显式关闭」。
            public bool? EnablePatchSkeletonConversion { get; set; }
            // Patch 骨架转换的缩放模式：关闭（默认）= 保留来源比例的逐骨定位；
            // 开启 = 以根骨等比缩放、子骨继承、再补偿高度使接地与缩放前一致。
            // 可空以区分「从没设过」与「显式关闭」，老配置按默认开启处理。
            public bool? PatchSkeletonUniformRootScale { get; set; }
            // 列表顶部的自动分类筛选条是否显示。默认开。
            public bool CategoryFilterEnabled { get; set; } = true;
            // 用户自建分类，以及"某个 Mod 手动归到哪个分类"的覆盖（Mod Guid → 分类键）。
            public List<CustomCategoryRecord>? CustomCategories { get; set; }
            public Dictionary<string, string>? CategoryOverrides { get; set; }
        // 旧的二态开关。保留字段只为读取历史设置并迁移，新代码一律读写 ArmorMappingMode。
        public bool DeployLuaMods { get; set; } = true;
        // 护甲映射模式（ArmorMappingMode 的整数值）。null 表示尚未迁移。
        public int? ArmorMappingMode { get; set; }
        // 上面那个数字用的是哪一套口径。**改枚举数值时必须靠它区分新旧**：
        // 旧口径 0=独占 / 1=外置 / 2=真映射；新口径 0=关闭 / 1=独占 / 2=外置。
        // 没有这个字段（null/0）的存档一律按旧口径翻译，见 ArmorMappingModes.MigrateStoredValue。
        public int? MappingModeSchema { get; set; }
        // 历史内置 Lua 开关：保留已有 bool 及缺省语义，设置页不再提供它。
        // 可空仍区分"从没存过"与"显式关掉"；两个模式的选项/归一不再依赖此值。
        public bool? BuiltInLuaEnabled { get; set; }
        // 物理骨骼模式（PhysicsMode 的整数值）。null 表示尚未设置 ⇒ 默认关闭。
        public int? PhysicsMode { get; set; }
            public string? DefaultExportPath { get; set; }
            // VPK 构建时的角色头部缩放比例。null = 从没设过 ⇒ 用 DefaultHeadScale。
            //
            // 为什么可空而不是给个默认值：默认值 8/7 是个无限小数，
            // 存成 JSON 会变成 1.1428571428571428；可空能让"没动过"这件事保持可辨认，
            // 也就不会因为一次读写的往返把它截断成别的数。
            public double? HeadScale { get; set; }
            // 完整保留本版本尚不认识的设置（包括 bool / 嵌套对象）；普通设置更新及 Clone 不丢字段。
            [JsonExtensionData]
            public Dictionary<string, JsonElement>? ExtensionData { get; set; }
        }

        public const string DefaultAssetMetadataRepository = GitHubAssetMetadataSyncService.DefaultRepositoryRawBaseUrl;
        public const string DefaultExportPath = "Output";

        /// <summary>
        /// 头部缩放比例的默认值 = <b>现行比例</b> <c>8/7 ≈ 1.142857</c>。
        /// <para>
        /// 这个值来自 <c>RetargetOptions.HeadScale</c>（当初对着一批模型实机调出来的经验值），
        /// 两边必须一致：设置里没存过时管理器不会传 <c>--head-scale</c>，
        /// 转换器就用它自己的 8/7。改动这里等于改动"默认观感"，别只改一边。
        /// </para>
        /// </summary>
        public const double DefaultHeadScale = 8.0 / 7.0;

        public const double MinHeadScale = 0.5;
        public const double MaxHeadScale = 2.0;

        /// <summary>
        /// 读取头部缩放比例（已收敛到 <see cref="MinHeadScale"/>..<see cref="MaxHeadScale"/>）。
        /// 坏值一律退回默认值，不抛——设置项读失败不该让整页打不开。
        /// </summary>
        public static double GetHeadScale()
        {
            try
            {
                var stored = LoadAll()?.HeadScale;
                return stored is { } value && double.IsFinite(value)
                    ? Math.Clamp(value, MinHeadScale, MaxHeadScale)
                    : DefaultHeadScale;
            }
            catch { return DefaultHeadScale; }
        }

        /// <summary>
        /// 写头部缩放比例。超出范围<b>拒绝</b>（返回 false，界面把输入框回滚），
        /// 不做静默夹取 —— 静默夹取会让用户以为自己填的值生效了。
        /// </summary>
        public static bool SetHeadScale(double value)
        {
            if (!double.IsFinite(value) || value < MinHeadScale || value > MaxHeadScale) return false;
            try
            {
                Update(model => model.HeadScale = value);
                ApplyToVpkBuild();
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 把建包用的全局几何参数同步到 <see cref="VpkRebuildService"/>。
        /// <para>
        /// 与 <see cref="ApplyToLuaDeployment"/> 同一套理由：Core 不读管理器设置，
        /// 所以每次改值（以及启动那一次）都得把它推进静态字段，否则"改了没生效"，
        /// 而日志里什么线索都没有。
        /// </para>
        /// </summary>
        public static void ApplyToVpkBuild()
        {
            VpkRebuildService.PrepareNativeSkeletonAsync = NativeSkeletonRebuildAdapter.PrepareAsync;
            // 没设过就不传（null）：让转换器用它自己的 8/7，命令行参数也就与以前完全一致。
            VpkRebuildService.HeadScale = LoadAll()?.HeadScale is { } stored && double.IsFinite(stored)
                ? Math.Clamp(stored, MinHeadScale, MaxHeadScale)
                : null;
        }

        public static string GetDefaultExportPath()
        {
            try
            {
                var configured = LoadAll()?.DefaultExportPath;
                return string.IsNullOrWhiteSpace(configured) ? DefaultExportPath : configured.Trim();
            }
            catch { return DefaultExportPath; }
        }

        public static bool SetDefaultExportPath(string? path)
        {
            try
            {
                Update(model => model.DefaultExportPath = string.IsNullOrWhiteSpace(path) ? DefaultExportPath : path.Trim());
                return true;
            }
            catch { return false; }
        }

        public static string GetResolvedDefaultExportPath()
        {
            var configured = GetDefaultExportPath();
            try
            {
                return Path.GetFullPath(Path.IsPathRooted(configured)
                    ? configured
                    : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, configured));
            }
            catch
            {
                return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DefaultExportPath);
            }
        }

        /// <summary>
        /// 外置运行时包的固定根目录：<c>%LOCALAPPDATA%\HD2ModManager\LuaPackages</c>。
        /// 外观映射沿用 <c>wardrobe</c>；成套 R24 物理 ZIP 放在 <c>physbone-r24</c>，不删除旧目录。
        ///
        /// 不跟随"默认导出路径"：那个是给转换产物用的，外置运行时包在这里由用户手动导入库。
        /// </summary>
        public static string GetLuaPackagesDirectory()
        {
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "HD2ModManager", "LuaPackages");
        }

        public static string? GetLanguage()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return null;
                var json = File.ReadAllText(SettingsPath);
                var model = JsonSerializer.Deserialize<SettingsModel>(json);
                return model?.Language;
            }
            catch { return null; }
        }

        public static bool GetAutoUpdateAssetMetadata()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return false;
                var json = File.ReadAllText(SettingsPath);
                var model = JsonSerializer.Deserialize<SettingsModel>(json);
                return model?.AutoUpdateAssetMetadata ?? false;
            }
            catch { return false; }
        }

        public static bool SetAutoUpdateAssetMetadata(bool enabled)
        {
            try
            {
                Update(model => model.AutoUpdateAssetMetadata = enabled);
                return true;
            }
            catch { return false; }
        }

        public static DateTime? GetLastAssetMetadataCheckUtc() => LoadAll()?.LastAssetMetadataCheckUtc;

        public static bool SetLastAssetMetadataCheckUtc(DateTime? value)
        {
            try
            {
                Update(model => model.LastAssetMetadataCheckUtc = value);
                return true;
            }
            catch { return false; }
        }

        public static int GetAssetMetadataCheckIntervalHours() => NormalizeInterval(LoadAll()?.AssetMetadataCheckIntervalHours);

        public static bool SetAssetMetadataCheckIntervalHours(int value)
        {
            try
            {
                Update(model => model.AssetMetadataCheckIntervalHours = NormalizeInterval(value));
                return true;
            }
            catch { return false; }
        }

        public static bool GetAutoCheckGameDataIndex() => LoadAll()?.AutoCheckGameDataIndex ?? true;

        public static bool SetAutoCheckGameDataIndex(bool enabled)
        {
            try
            {
                Update(model => model.AutoCheckGameDataIndex = enabled);
                return true;
            }
            catch { return false; }
        }

        public static DateTime? GetLastGameDataIndexCheckUtc() => LoadAll()?.LastGameDataIndexCheckUtc;

        public static bool SetLastGameDataIndexCheckUtc(DateTime? value)
        {
            try
            {
                Update(model => model.LastGameDataIndexCheckUtc = value);
                return true;
            }
            catch { return false; }
        }

        public static int GetGameDataIndexCheckIntervalHours() => NormalizeInterval(LoadAll()?.GameDataIndexCheckIntervalHours);

        public static bool SetGameDataIndexCheckIntervalHours(int value)
        {
            try
            {
                Update(model => model.GameDataIndexCheckIntervalHours = NormalizeInterval(value));
                return true;
            }
            catch { return false; }
        }

        public static bool GetCategoryFilterEnabled() => LoadAll()?.CategoryFilterEnabled ?? true;

        public static bool SetCategoryFilterEnabled(bool enabled)
        {
            try { Update(model => model.CategoryFilterEnabled = enabled); return true; }
            catch { return false; }
        }

        public static (IReadOnlyList<CustomCategoryRecord> Custom, IReadOnlyDictionary<string, string> Overrides) GetCategoryUserData()
        {
            var model = LoadAll();
            return (model?.CustomCategories ?? new List<CustomCategoryRecord>(),
                model?.CategoryOverrides ?? new Dictionary<string, string>());
        }

        public static bool SetCategoryUserData(IReadOnlyList<CustomCategoryRecord> custom, IReadOnlyDictionary<string, string> overrides)
        {
            try
            {
                Update(model =>
                {
                    model.CustomCategories = custom.ToList();
                    model.CategoryOverrides = new Dictionary<string, string>(overrides, StringComparer.OrdinalIgnoreCase);
                });
                return true;
            }
            catch { return false; }
        }

        public static bool GetEnablePatchSkeletonConversion()
            => LoadAll()?.EnablePatchSkeletonConversion ?? true;

        public static bool SetEnablePatchSkeletonConversion(bool enabled)
        {
            try { Update(model => model.EnablePatchSkeletonConversion = enabled); return true; }
            catch { return false; }
        }

        /// <summary>Patch 骨架转换是否使用「根骨等比缩放 + 子骨继承 + 接地补偿」。默认开启。</summary>
        public static bool GetPatchSkeletonUniformRootScale() => LoadAll()?.PatchSkeletonUniformRootScale ?? true;

        public static bool SetPatchSkeletonUniformRootScale(bool enabled)
        {
            try { Update(model => model.PatchSkeletonUniformRootScale = enabled); return true; }
            catch { return false; }
        }

        public static bool GetAskToInstallSkeletonAnimation() => LoadAll()?.AskToInstallSkeletonAnimation ?? true;

        public static bool SetAskToInstallSkeletonAnimation(bool enabled)
        {
            try { Update(model => model.AskToInstallSkeletonAnimation = enabled); return true; }
            catch { return false; }
        }

        public static bool GetAutoImportToActiveProfile() => LoadAll()?.AutoImportToActiveProfile ?? true;

        public static bool SetAutoImportToActiveProfile(bool enabled)
        {
            try { Update(model => model.AutoImportToActiveProfile = enabled); return true; }
            catch { return false; }
        }

        /// <summary>是否在单骨架导入的倍率输入步骤打开倍率视界对比窗口。默认开启。</summary>
        public static bool GetEnableScaleVisionCompare() => LoadAll()?.EnableScaleVisionCompare ?? true;

        public static bool SetEnableScaleVisionCompare(bool enabled)
        {
            try { Update(model => model.EnableScaleVisionCompare = enabled); return true; }
            catch { return false; }
        }

        /// <summary>全局唯一主骨架 Mod 的 Guid；null 表示当前没有主骨架。</summary>
        public static string? GetPrimarySkeletonModId()
        {
            try
            {
                var id = LoadAll()?.PrimarySkeletonModId;
                return string.IsNullOrWhiteSpace(id) ? null : id;
            }
            catch { return null; }
        }

        public static bool SetPrimarySkeletonModId(string? modId)
        {
            try
            {
                Update(model => model.PrimarySkeletonModId = string.IsNullOrWhiteSpace(modId) ? null : modId);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 上次 <see cref="GetArmorMappingMode"/> 是否把存档里的旧口径翻译成了新口径。
        /// 只用来决定"要不要在启动时告诉用户一声"，不参与任何决策——实际生效模式永远是
        /// <see cref="LuaDeploymentService.MappingMode"/>。
        /// </summary>
        public static bool LastMappingModeWasMigrated { get; private set; }

        /// <summary>
        /// 读取护甲映射模式，并同步到 <see cref="LuaDeploymentService.MappingMode"/>——
        /// 计划阶段只读静态字段，不读磁盘。
        /// </summary>
        public static ArmorMappingMode GetArmorMappingMode()
        {
            ArmorMappingMode mode;
            LastMappingModeWasMigrated = false;
            try
            {
                var model = LoadAll();
                if (model?.ArmorMappingMode is int stored)
                {
                    // **必须带 schema 读。** 旧口径 0=独占 / 1=外置 / 2=真映射，
                    // 新口径 0=关闭 / 1=独占 / 2=外置。直接当新值读会把"开着独占"的用户
                    // 悄悄变成"关闭"。
                    var schema = model.MappingModeSchema ?? 0;
                    mode = ArmorMappingModes.MigrateStoredValue(stored, schema);
                    LastMappingModeWasMigrated = schema < ArmorMappingModes.CurrentSchema
                        && stored != (int)mode;
                }
                else
                {
                    // 没有这两个字段的更早版本：旧开关关闭时是把脚本交给外置加载器。
                    mode = model?.DeployLuaMods == false
                        ? ArmorMappingMode.ExternalLuaEntry
                        : ArmorMappingModes.Default;
                }
                // 历史「独占」统一收敛到外置；读取不写回，关闭与未知值仍关闭。
                mode = ArmorMappingModes.Normalize((int)mode, GetBuiltInLuaEnabled());
            }
            catch
            {
                mode = ArmorMappingModes.Normalize((int)ArmorMappingModes.Default, GetBuiltInLuaEnabled());
            }
            LuaDeploymentService.MappingMode = mode;
            return mode;
        }

        public static bool SetArmorMappingMode(ArmorMappingMode mode)
        {
            // 收敛到真正会生效的档：存得下、读出来却被收敛，会让设置页上的数字和实际行为对不上。
            mode = ArmorMappingModes.Normalize((int)mode, GetBuiltInLuaEnabled());
            LastMappingModeWasMigrated = false;
            LuaDeploymentService.MappingMode = mode;
            try
            {
                Update(model =>
                {
                    model.ArmorMappingMode = (int)mode;
                    model.MappingModeSchema = ArmorMappingModes.CurrentSchema;
                    // 同步旧字段，便于回退到旧版本时行为不突变。
                    model.DeployLuaMods = mode.UsesRuntimeLua();
                });
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 兼容历史内置 Lua 开关，保留已存 bool 与原缺省语义；设置页不再提供该项。
        /// 该值不再决定映射/物理的可选模式或默认值，不在读取时强制修改用户设置。
        /// </summary>
        public static bool GetBuiltInLuaEnabled()
        {
            bool enabled;
            try { enabled = LoadAll()?.BuiltInLuaEnabled ?? true; }
            catch { enabled = true; }
            LuaDeploymentService.BuiltInLuaEnabled = enabled;
            return enabled;
        }

        public static bool SetBuiltInLuaEnabled(bool enabled)
        {
            LuaDeploymentService.BuiltInLuaEnabled = enabled;
            try
            {
                Update(model => model.BuiltInLuaEnabled = enabled);
                // 保留历史兼容调用的同步语义；模式本身已统一归一，关闭不会被强制开启。
                if (!enabled)
                {
                    if (GetArmorMappingMode() == ArmorMappingMode.ExclusiveLuaEntry)
                        SetArmorMappingMode(ArmorMappingMode.ExternalLuaEntry);
                    GetPhysicsMode();
                }
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// 把三项 lua 相关设置一次性同步到 <see cref="LuaDeploymentService"/> 的静态字段。
        /// <para>
        /// ⚠️ 这三项在部署阶段都是**只读静态字段**（计划阶段不读磁盘），所以启动时必须
        /// 全部同步一次。少同步一项，那一项就停在默认值上，而设置页里明明显示"已开启"——
        /// 2026-11-01 实机就是这样：物理模式存着「独占 boot」，但启动时没人读它，
        /// 静态字段停在默认的「关闭」，于是部署出来的 patch 里根本没有物理运行时，
        /// 游戏里从头到尾没有任何反应，日志都不会被创建。
        /// </para>
        /// <para>
        /// 设置页改值时各自会同步，所以启动这一次就够；但必须三项都读。
        /// </para>
        /// </summary>
        public static void ApplyToLuaDeployment()
        {
            // 顺序有依赖：另外两项的合法性都要看总开关，所以先读它。
            GetBuiltInLuaEnabled();
            GetArmorMappingMode();
            GetPhysicsMode();
            // 求解器也必须在启动时同步一次。
            // 教训（2026-11-01）：物理那几项曾经只读静态字段、启动时漏同步一项，
            // 结果"配了也不生效"，而日志里什么线索都没有。
        }

        /// <summary>
        /// 读取物理骨骼模式并同步到 <see cref="LuaDeploymentService.PhysicsMode"/>。
        /// 历史独占值收敛到外置；关闭与未知值仍关闭，读取不写回。
        /// </summary>
        public static PhysicsMode GetPhysicsMode()
        {
            PhysicsMode mode;
            try
            {
                var model = LoadAll();
                mode = model?.PhysicsMode is int stored
                    ? (Enum.IsDefined(typeof(PhysicsMode), stored) ? (PhysicsMode)stored : PhysicsModes.Default)
                    : PhysicsModes.Default;
                mode = PhysicsModes.Normalize((int)mode, GetBuiltInLuaEnabled());
            }
            catch
            {
                mode = PhysicsModes.Default;
            }
            LuaDeploymentService.PhysicsMode = mode;
            return mode;
        }

        public static bool SetPhysicsMode(PhysicsMode mode)
        {
            // 与读取口径一致；保留关闭意图，历史独占值不再写回不可选模式。
            mode = PhysicsModes.Normalize((int)mode, GetBuiltInLuaEnabled());
            LuaDeploymentService.PhysicsMode = mode;
            try
            {
                Update(model => model.PhysicsMode = (int)mode);
                return true;
            }
            catch { return false; }
        }

        public static string GetAssetMetadataRepository()
        {
            try
            {
                var model = LoadAll();
                return string.IsNullOrWhiteSpace(model?.AssetMetadataRepository) ? DefaultAssetMetadataRepository : model!.AssetMetadataRepository!;
            }
            catch { return DefaultAssetMetadataRepository; }
        }

        public static bool SetAssetMetadataRepository(string? repository)
        {
            try
            {
                Update(model => model.AssetMetadataRepository = string.IsNullOrWhiteSpace(repository) ? DefaultAssetMetadataRepository : repository);
                return true;
            }
            catch { return false; }
        }

        public static bool SetLanguage(string culture)
        {
            try
            {
                Update(model => model.Language = culture);
                return true;
            }
            catch { return false; }
        }

        public static string? GetSelectedProfileKey()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return null;
                var json = File.ReadAllText(SettingsPath);
                var model = JsonSerializer.Deserialize<SettingsModel>(json);
                return model?.SelectedProfileKey;
            }
            catch { return null; }
        }

        public static bool SetSelectedProfileKey(string? key)
        {
            try
            {
                Update(model => model.SelectedProfileKey = key);
                return true;
            }
            catch { return false; }
        }

        private static SettingsModel? LoadAll()
        {
            lock (SettingsGate)
            {
                if (_cachedSettings is not null) return _cachedSettings;
            }
            try
            {
                if (!File.Exists(SettingsPath)) return null;
                var json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<SettingsModel>(json);
                lock (SettingsGate) return _cachedSettings ??= loaded;
            }
            catch { return null; }
        }

        private static int NormalizeInterval(int? value)
        {
            var interval = value ?? 24;
            return interval is 0 or 6 or 24 or 168 ? interval : 24;
        }

        private static void Save(SettingsModel model)
        {
            lock (SettingsGate)
            {
                // 在 gate 内捕获不可变快照，避免旧 setter 快照覆盖较新的内存设置。
                _cachedSettings = model;
                var snapshot = Clone(model);
                var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
                _pendingSave = _pendingSave.ContinueWith(
                    _ => File.WriteAllTextAsync(SettingsPath, json),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default).Unwrap();
            }
        }

        private static void Update(Action<SettingsModel> update)
        {
            lock (SettingsGate)
            {
                var model = _cachedSettings ?? LoadAllUnsafe() ?? new SettingsModel();
                update(model);
                _cachedSettings = model;
                var snapshot = Clone(model);
                var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
                _pendingSave = _pendingSave.ContinueWith(
                    _ => File.WriteAllTextAsync(SettingsPath, json),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default).Unwrap();
            }
        }

        private static SettingsModel? LoadAllUnsafe()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return null;
                return JsonSerializer.Deserialize<SettingsModel>(File.ReadAllText(SettingsPath));
            }
            catch { return null; }
        }

        private static SettingsModel Clone(SettingsModel model)
            => JsonSerializer.Deserialize<SettingsModel>(JsonSerializer.Serialize(model)) ?? new SettingsModel();

        // 退出前调用，等待已排队的设置写入完成；普通 setter 不再阻塞 UI 文件 IO。
        public static Task FlushAsync()
        {
            lock (SettingsGate) return _pendingSave;
        }

        public static string GetDefaultModLibraryFolder()
        {
            var recommended = GetRecommendedModLibraryFolder();
            return CanUseDirectory(recommended) ? recommended : GetPortableModLibraryFolder();
        }

        public static string GetPortableModLibraryFolder() => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "mods");

        public static string GetRecommendedModLibraryFolder()
        {
            var data = GetGameDataFolder();
            if (string.IsNullOrWhiteSpace(data)) return GetPortableModLibraryFolder();
            var gameDirectory = Directory.GetParent(data)?.FullName;
            var commonDirectory = gameDirectory is null ? null : Directory.GetParent(gameDirectory)?.FullName;
            return string.IsNullOrWhiteSpace(commonDirectory)
                ? GetPortableModLibraryFolder()
                : Path.Combine(commonDirectory, "HD2ModManager", "mods");
        }

        public static void EnsureDefaultModLibraryFolder()
        {
            var portable = GetPortableModLibraryFolder();
            Update(model =>
            {
                if (!string.IsNullOrWhiteSpace(model.ModLibraryFolder)) return;
                model.ModLibraryFolder = Directory.Exists(portable) && Directory.EnumerateFileSystemEntries(portable).Any()
                    ? portable
                    : GetDefaultModLibraryFolder();
            });
        }

        // Must run before services capture StoragePaths. It never replaces a user-selected path.
        public static void InitializeDefaultPaths()
        {
            if (string.IsNullOrWhiteSpace(GetGameDataFolder())) TryDetectAndSetGameDataFolder();
            EnsureDefaultModLibraryFolder();
        }

        public static StoragePaths CreateStoragePaths()
            => new(AppDomain.CurrentDomain.BaseDirectory, GetModLibraryFolder());

        public static string GetModLibraryFolder()
        {
            try
            {
                var model = LoadAll();
                var p = model?.ModLibraryFolder;
                if (string.IsNullOrWhiteSpace(p)) return GetDefaultModLibraryFolder();
                return p!;
            }
            catch { return GetDefaultModLibraryFolder(); }
        }

        public static bool SetModLibraryFolder(string? folder)
        {
            try
            {
                Update(model => model.ModLibraryFolder = folder);
                return true;
            }
            catch { return false; }
        }

        private static bool CanUseDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            var probe = Path.Combine(path, $".hd2-write-probe-{Guid.NewGuid():N}.tmp");
            try
            {
                Directory.CreateDirectory(path);
                File.WriteAllText(probe, "probe");
                return true;
            }
            catch { return false; }
            finally { try { if (File.Exists(probe)) File.Delete(probe); } catch { } }
        }

        public static string GetGameDataFolder()
        {
            try
            {
                var model = LoadAll();
                var p = model?.GameDataFolder;
                return p ?? string.Empty;
            }
            catch { return string.Empty; }
        }

        public static bool IsGameDataFolderValid(string? folder = null)
        {
            try
            {
                var dataFolder = string.IsNullOrWhiteSpace(folder) ? GetGameDataFolder() : folder;
                if (string.IsNullOrWhiteSpace(dataFolder) || !Directory.Exists(dataFolder)) return false;
                var gameDirectory = Directory.GetParent(Path.GetFullPath(dataFolder))?.FullName;
                return !string.IsNullOrWhiteSpace(gameDirectory)
                    && File.Exists(Path.Combine(gameDirectory, "bin", "helldivers2.exe"));
            }
            catch { return false; }
        }

        public static bool SetGameDataFolder(string? folder)
        {
            try
            {
                Update(model => model.GameDataFolder = folder);
                return true;
            }
            catch { return false; }
        }

        // 自动查找游戏 data 目录并写入设置；找不到时保留原有设置不动。
        // Auto-detects the game data directory and persists it; keeps the existing setting when nothing is found.
        public static string TryDetectAndSetGameDataFolder()
        {
            var detected = CoreServices.CreateGameDataLocator().Locate()?.GameDataDirectory ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(detected))
            {
                SetGameDataFolder(detected);
            }
            return detected;
        }
    }
}
