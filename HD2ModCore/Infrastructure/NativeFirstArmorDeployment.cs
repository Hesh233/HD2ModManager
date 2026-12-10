using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HD2ModCore.Domain;

namespace HD2ModCore.Infrastructure;

/// <summary>Resolve native-first intent against authoritative kit facts and the final enabled patch plan.</summary>
internal static class NativeFirstArmorDeployment
{
    internal const ulong UnitAssetTypeId = 0xe0a48d0be9a7453f;
    private const ulong Machine = 0xa486d4045106165c, Clip = 0x931e336d7646cc26;
    /// <summary>模型目录里的"扩展骨表已并入显示件同包"标记（由单骨架物理烘培写入）。</summary>
    internal const string ExtendedSkeletonMarker = "extended-skeleton.json";
    private static readonly IReadOnlyDictionary<ulong, ulong> EmptyAttach = new Dictionary<ulong, ulong>();
    private static readonly uint[] BodySlots = [2, 3, 4, 5, 6, 7];
    private sealed record Model(
        ModNodeId Node, string Folder, string Payload, string? ModelKey, uint[] MappedTargets, string? ArchiveTarget);
    private sealed record ClipSet(ModNodeId Node, JsonElement Metadata, string Folder);
    /// <summary>一套模型的路由片段：<c>Body</c> 进 v2 的 models 表，<c>Layout</c> 是所有模型共用的原生骨架布局。</summary>
    private sealed record ModelRoute(string Name, string Body, string Layout);
    private sealed record Body(ulong[] Required, ulong[] Allowed, (ulong Id, int Count)[] Display, uint Mask);

    /// <summary>
    /// 路由生成结果。<c>Route</c> 为 null 表示这次没有可用的原生优先路由；
    /// <c>Issues</c> 里的 Warning 记录"哪套模型没接上、为什么"，不阻断部署。
    /// <c>Attach</c> 是"显示 Unit → 独立动画状态机"的部署期改写清单，只在 extend（骨架与通道一起换）
    /// 路线非空：这些 Unit 出生时必须自带 animator，否则运行时 set 状态机会在引擎里空指针崩掉。
    /// </summary>
    internal sealed record Result(string? Route, IReadOnlyList<CoreIssue> Issues,
        IReadOnlyDictionary<ulong, ulong> Attach)
    {
        internal string? ManualRoutes { get; init; }
        internal string? Mdl3Data { get; init; }
    }

    internal static async ValueTask<Result> BuildAsync(ApplyPlan plan, Profile profile, LibrarySnapshot snapshot,
        string mods, StoragePaths paths, CancellationToken token, RuntimeArmorRegistryDocument? registry = null,
        bool mappingEnabled = true, bool includeManualRoutes = false, bool includeMdl3Data = false)
    {
        if (!NativeFirstArmorMode.Enabled || plan.Issues.Any(i => i.Severity == CoreIssueSeverity.Error))
            return new(null, Array.Empty<CoreIssue>(), EmptyAttach);
        // 映射总开关关闭 = 不读映射表，改为"对全部原生护甲通用"。
        // 以前关闭后仍按残留映射行生成，条目少的模型（test01 只有 1 条）就只在那一套护甲上生效，
        // 观感是"关了映射就没有路由"。通配模式让关闭映射后的覆盖不再取决于映射行数量。
        var wildcard = !mappingEnabled;
        var issues = new List<CoreIssue>();
        // 显示 Unit → 状态机：只有 extend 路线（有 patch_2 扩展骨表）才需要，见 BuildModel。
        var attach = new Dictionary<ulong, ulong>();
        var root = Path.GetFullPath(mods).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var enabled = profile.Entries.Select(e => e.NodeId).Distinct().Where(snapshot.Nodes.ContainsKey)
            .Select(id => (Id:id, Folder:Path.GetFullPath(Path.Combine(root,snapshot.Nodes[id].RelativePath)))).ToArray();
        var models = new List<Model>();
        foreach (var (id, folder) in enabled)
        {
            Require(folder.StartsWith(root,StringComparison.OrdinalIgnoreCase),"模组路径不在当前库内。");
            if (!NativeFirstArmorMode.AppliesTo(folder)) continue;
            var modelKey = VpkCustomModelFile.TryReadModel(folder)?.Key;
            var mapped = wildcard || registry is null || string.IsNullOrWhiteSpace(modelKey)
                ? Array.Empty<uint>()
                : registry.Mappings
                    .Where(mapping => mapping.IsModelMapping
                        && string.Equals(mapping.ModelKey, modelKey, StringComparison.Ordinal))
                    .Select(mapping => mapping.TargetItemId).Distinct().Order().ToArray();
            var wardrobeTarget = (await VpkModWardrobeService.ReadAsync(folder, token).ConfigureAwait(false)).TargetArmorArchiveId;
            // 通配模式不看 wardrobe 目标：只要模型本身是原生优先模型，就应该参与全护甲路由。
            if (!wildcard && mapped.Length == 0 && (string.IsNullOrWhiteSpace(wardrobeTarget)
                || RuntimeArmorRegistryService.TryReadCustomModelKey(wardrobeTarget, out _))) continue;
            if (wardrobeTarget is not null)
                Require(wardrobeTarget.Length is >= 1 and <= 16 && wardrobeTarget.All(Uri.IsHexDigit),
                    "wardrobe.json 里选择的是无效的原生护甲归档。");
            models.Add(new(id, folder, ModNodePayloadLayout.TryGetExistingVpkPatchDirectory(folder)!,
                modelKey, mapped, wardrobeTarget));
        }
        var regularSupported = includeMdl3Data
            && await R29Mdl3Companion.SupportsRegularAppearancesAsync(plan, token).ConfigureAwait(false);
        if (models.Count==0 && !regularSupported) return new(null, issues, EmptyAttach);
        // 一个配置可以装多套（2026-12-02 取消"只能启用一套"）：每套各自解析配对动画、原生身体与外来部件，
        // 运行时按"身上穿的是哪套"选择，详见路由 v2 与 native-first-v11 的 authenticate。
        var companionsByModel=new Dictionary<ModNodeId,List<ClipSet>>();
        // 方案 A（同 id 覆盖）把原生 avatar 的骨架加宽了：骨表 90 → 115，Unit 节点 107 → 132。
        // R27 路由里 route.avatar.count 必须等于 U.num_scene_graph_items(avatar)，否则
        // native_first_avatar.lua 会在 local_avatar_layout 处直接拒绝接手 —— 实机表现就是
        // "切到别的单骨架模型，骨架路由没生效"。这里把加宽后的节点数取出来给路由用。
        var (avatarOverrideNodes, avatarOverrideConflict) = AvatarOverrideNodeCount(snapshot, enabled);
        if (avatarOverrideConflict is not null)
            issues.Add(new CoreIssue(CoreIssueSeverity.Warning, "NativeFirstAvatarOverrideConflict",
                avatarOverrideConflict, null));
        foreach(var (id,folder) in enabled)
        {
            var metadata=Path.Combine(folder,"independent-animation.json");
            if (!File.Exists(metadata)) continue;
            var doc=Read(metadata);
            // 方案 A（Unit/Bones/StateMachine 同 id 覆盖原生 avatar）不需要 spawn 路由：
            // 它由游戏自己的穿甲加载顶替原生资源，任何 Lua 接管都会把这份覆盖挡回 spawn 路线。
            if (doc.TryGetProperty("avatarOverride",out var avatarOverride) && avatarOverride.ValueKind==JsonValueKind.True) continue;
            // 旧 spawn 路线与同 id 覆盖不能共存：覆盖包把原生 avatar 的骨表从 90 根加宽到 115 根、
            // 掩码行改成 80×115；而旧配套（independent-animation-extra-fsm-v1）里的状态机掩码表、
            // 动画通道宽度都是按 **90 根骨** 烘的。同一份配置里两者同时生效时，引擎会按加宽后的
            // avatar 去读那张 90 宽的表 —— 2026-12-06 实机：切到 test04 护甲，日志停在
            // `fsm_retirement_wait` 之后再没有一帧（AV）。12-05 没有 方案 A 包时同一套 test04
            // 是能跑的，差异就是这张被加宽的骨表。
            // 这里只跳过它的 spawn 路由（该护甲保持原生外观，不崩），并提示重打包成同 id 覆盖。
            if (avatarOverrideNodes is not null)
            {
                var contract=doc.TryGetProperty("contract",out var contractValue) ? contractValue.GetString() : null;
                issues.Add(new CoreIssue(CoreIssueSeverity.Warning,"NativeFirstAvatarOverrideConflict",
                    $"「{Name(snapshot,id)}」是旧 spawn 路由配套（契约 {contract??"未知"}），而本配置已启用同 id 覆盖："
                    + $"原生 avatar 骨架被加宽到 {avatarOverrideNodes} 节点 / 115 根骨，掩码 80×115。"
                    + "旧配套的状态机掩码与动画通道是 90 根骨宽，同一份配置里不能共存（会崩游戏）。"
                    + "已跳过它的 spawn 路由，该护甲保持原生外观；请用新版流程把它重打包成同 id 覆盖。",
                    folder,id));
                continue;
            }
            if (!doc.TryGetProperty("sourceModelNodeId",out var source) || !Guid.TryParse(source.GetString(),out var g)) continue;
            var owner=new ModNodeId(g);
            if (!companionsByModel.TryGetValue(owner,out var owned)) companionsByModel[owner]=owned=[];
            owned.Add(new(id,doc,folder));
        }
        var authority=await ArmorAuthorityIndexReader.TryReadAsync(paths,token).ConfigureAwait(false);
        if (authority is null && models.Count == 0) return new(null, issues, EmptyAttach);
        Require(authority is not null,"没有已安装游戏的装备权威索引，请先刷新索引。");
        var built=new List<ModelRoute>();
        var manualBuilt=new List<ModelRoute>();
        var mdl3Models = new Dictionary<ModNodeId, R29Mdl3Deployment.Model>();
        var stockAnimator = new Lazy<Task<R294AnimatorLayout?>>(() => R294AnimatorLayout.ReadStockAsync(plan.GameDataDirectory, token, includeLinkBones: regularSupported));
        var animatorChecks = new Dictionary<ulong,bool>();
        foreach (var model in models)
        {
            // 映射页的显式行优先；它无效时不回退到 wardrobe.json。旧目标只在没有显式行时生效。
            var (targets,unresolved) = ResolveTargets(authority!, model, wildcard);
            var before = built.Count;
            var acceptedTargets = includeManualRoutes ? new HashSet<uint>() : null;
            // 目标解析不出来（索引里没有这套护甲、半边目标配不上……）也只跳过这一条并记警告：
            // 2026-12-02 起不再让任何一条坏目标把整份配置挡在游戏外。
            var reported = unresolved.Length > 0;
            foreach (var (raw,error) in unresolved)
                issues.Add(new CoreIssue(CoreIssueSeverity.Warning,"NativeFirstRouteSkipped",
                    raw == 0
                        ? $"「{Name(snapshot,model.Node)}」未参与原生优先换甲：{error}"
                        : $"「{Name(snapshot,model.Node)}」的映射目标 {raw} 未参与原生优先换甲：{error}",
                    null,model.Node));
            foreach (var target in targets)
            {
                // 单套模型自己的问题（目标不是护甲、缺同套头盔、缺动画包……）只跳过这一套。
                ModelRoute? route;
                try { route = await BuildModel(model,target.Armor,target.Helmets,authority!).ConfigureAwait(false); }
                catch (InvalidDataException error)
                {
                    reported = true;
                    issues.Add(new CoreIssue(CoreIssueSeverity.Warning,"NativeFirstRouteSkipped",
                        $"「{Name(snapshot,model.Node)}」未参与原生优先换甲（目标 {target.Armor}）：{error.Message}",
                        null,model.Node));
                    continue;
                }
                if (route is not null)
                {
                    built.Add(route);
                    acceptedTargets?.Add(target.Armor);
                }
            }
            if (built.Count == before && !reported)
                issues.Add(new CoreIssue(CoreIssueSeverity.Warning,"NativeFirstRouteSkipped",
                    $"「{Name(snapshot,model.Node)}」没有可对应的原生身体部位，未参与原生优先换甲。",null,model.Node));

            // 只给已通过正常部署验证的模型编入一条手动配对：导入时登记且唯一解析的原生套装。
            // 不写映射，不塞进自动/远端路由，不给可疑旧归档或完全未认证的模型开后门。
            if (includeManualRoutes && !wildcard && model.MappedTargets.Length > 0 && built.Count > before
                && !string.IsNullOrWhiteSpace(model.ArchiveTarget))
            {
                try
                {
                    var imported = ResolveArchiveTargets(authority!, model.ArchiveTarget).Single();
                    if (!acceptedTargets!.Contains(imported))
                    {
                        var manual = await BuildModel(model, imported, [], authority!, manual: true).ConfigureAwait(false);
                        if (manual is not null && manual.Layout == built[before].Layout) manualBuilt.Add(manual);
                    }
                }
                catch (InvalidDataException)
                {
                    // Optional local appearance must fail closed without disturbing the original plan.
                }
            }
        }
        var mdl3 = includeMdl3Data && (built.Count > 0 || regularSupported)
            ? await R29Mdl3Deployment.BuildAsync(plan, authority!, mdl3Models.Values, issues, token,
                regularSupported && avatarOverrideNodes is null ? snapshot : null, stockAnimator).ConfigureAwait(false)
            : null;
        if (built.Count==0)
        {
            // Ordinary-only profiles can still use F9; there are no automatic or remote matching rows.
            if (mdl3?.RegularAvatar is not { } avatar) return new(null, issues, EmptyAttach);
            return new($"{{version=2,avatar={avatar},models={{}}}}", issues, EmptyAttach) { Mdl3Data = mdl3.Data };
        }
        // 多套模型必须共用同一副原生骨架布局，否则运行时的头像/原生机器对不上。
        Require(built.Select(b=>b.Layout).Distinct().Count()==1,
            $"多套模型的原生骨架布局不一致（{string.Join("、",built.Select(b=>$"「{b.Name}」{b.Layout}"))}）；请只保留共用同一副原生骨架的模型。");
        var text = built.Count==1
            ? $"{{version=1,avatar={built[0].Layout},"+built[0].Body+"}"
            : $"{{version=2,avatar={built[0].Layout},models={{{string.Join(',',built.Select(b=>"{"+b.Body+"}"))}}}}}";
        return new(text, issues, attach)
        {
            Mdl3Data = mdl3?.Data,
            ManualRoutes = manualBuilt.Count == 0 ? null :
                "{" + string.Join(',', manualBuilt.Select(b => "{" + b.Body + "}")) + "}",
        };

        async ValueTask<ModelRoute?> BuildModel(Model model, uint targetItemId, ulong[] helmetTargets,
            GameDataAuthoritySnapshot authority, bool manual = false)
        {
        var companions=companionsByModel.TryGetValue(model.Node,out var list)?list:[];
        Require(companions.Count==1,$"「{Name(snapshot,model.Node)}」需要且只能启用一份绑定的独立动画包（当前 {companions.Count} 份）。");
        var animation=companions[0];
        var document=Read(Path.Combine(animation.Folder,"animation-route-profile.json"));
        var bind=Read(Path.Combine(model.Payload,"single-skeleton.json"));
        var info=VpkCustomModelFile.TryReadModel(model.Payload);
        Require(info is { SourceItemId:null, Pieces.Count:>0 },"独立模型没有基础部位登记。");
        var profileId=Text(animation.Metadata,"registeredProfileId");
        Require(profileId.Length==32 && profileId.All(Uri.IsHexDigit),"独立动画 Profile ID 无效。");
        Require(Text(animation.Metadata,"bindSha256").Equals(Text(bind,"bindSha256"),StringComparison.OrdinalIgnoreCase)
            && Text(animation.Metadata,"configSha256").Equals(Text(bind,"configSha256"),StringComparison.OrdinalIgnoreCase),
            "动画与独立模型的骨架或配置已不一致，请重建配套动画。");
        var route=Property(Property(document,"profiles"),profileId);
        var machineId=Hex(Text(route,"machineId"));
        var machinePath=Text(route,"machine");
        Require(machinePath==$"mods/hd2modmanager/single/{profileId}/state_machine","独立动画状态机路径与 Profile 不符。");
        var nativePath=Token(Text(document,"originalMachine"),192);
        var nativeMachine=Hex(Text(Property(document,"machineIds"),nativePath));
        var layouts=Property(document,"layouts");
        var native=layouts.EnumerateObject().Where(x=>Text(x.Value,"kind")=="native_avatar").ToArray();
        Require(native.Length==1,"缺少唯一原生骨架布局。");
        var avatar=Hex(native[0].Name);
        // 方案 A 覆盖包启用时，原生 avatar 的实际节点数已经被加宽（107 → 132）。
        // 路由里的 count 是运行时 owns_avatar 的硬校验，必须用真实节点数。
        var avatarCount=avatarOverrideNodes ?? LayoutCount(native[0].Value);

        var kits=authority.Kits;
        // 走到这里的目标都已经被 ResolveTargets 归一成身体护甲；下面两条 Require 只是守门。
        var selected=kits.Where(k=>k.Kind==GameDataEquipmentKitKind.Armor && k.ItemId==targetItemId).ToArray();
        Require(selected.Length==1,$"映射目标 ItemId {targetItemId} 没有唯一原生身体护甲条目；没有回退到旧目标。");
        var kit=selected[0];
        var helmets=HelmetUnits(kits.Where(k=>k.Kind==GameDataEquipmentKitKind.Helmet
                && k.SetId==kit.SetId && k.DlcId==kit.DlcId));
        // 同 (dlc, set) 一件都配不上时按"这套装备"的头盔兜底：索引里 11/138 件护甲的护甲 kit 与头盔 kit
        // 带的 dlc_id / set_id 不一致（CM-09、DS-191、DS-42、FS-34、O-44、B-24…），按严格配对永远查到 0 条。
        // 但它们确实属于同一副外观，所以放宽到"同一套"或"同一 dlc 同名"。不放宽的话这类护甲永远进不了
        // 原生优先：2026-12-02 之前是整条跳过。
        if (helmets.Length == 0)
        {
            var name=kit.DisplayName.Trim();
            helmets=HelmetUnits(kits.Where(k=>k.Kind==GameDataEquipmentKitKind.Helmet
                && ((kit.SetId != 0 && k.SetId==kit.SetId)
                    || (k.DlcId==kit.DlcId && string.Equals(k.DisplayName.Trim(),name,StringComparison.OrdinalIgnoreCase)))));
        }
        // 映射页显式选中的头盔（目标只选到头盔时补出来的"护甲 + 头盔"）也必须能认证，否则玩家
        // 戴着那只头盔时运行时不会接手。
        if (helmetTargets.Length > 0) helmets=helmets.Concat(helmetTargets).Distinct().Order().ToArray();
        Require(helmets.Length is >0 and <=16,$"目标护甲「{kit.DisplayName}」缺少可验证的同套原生头盔。");
        var stock=info!.Pieces!.Where(p=>p.Enabled && !p.IsReserved).ToArray();
        var displayHashes=new Dictionary<ulong,string>();
        var bodies=new List<Body>();
        foreach (uint variant in new uint[]{0,1})
        {
            var rows=NativeParts(kit,variant);
            var required=new List<ulong>();
            foreach (var slot in BodySlots)
            {
                var layer=rows.Where(p=>p.Slot==slot).Select(p=>p.PieceType).DefaultIfEmpty(uint.MaxValue).Max();
                var keys=rows.Where(p=>p.Slot==slot && p.PieceType==layer).Select(p=>p.UnitAssetKey.FileId).Distinct().ToArray();
                if (keys.Length==1) required.Add(keys[0]);
            }
            // 只要求"六个基础槽位各自唯一"。目标护甲的基础身体是否被别的护甲整套包含，**不再**作为拒绝理由：
            // 2026-12-02 那条判据把 138 套里的 48 套（B-08"轻装枪手"、B-01"战术"、FS-23…）直接挡在部署之外，
            // 代价是整个配置无法应用。改由运行时区分：见下方 foreign（同基础身体的其它护甲 Unit 一并交给
            // 运行时收集，命中即拒绝接管，原生保持不动）。
            // A Unit may occupy multiple slots. Detect only a full outfit, not just a shared chest ID.
            if (required.Count!=BodySlots.Length) continue;
            var display=new List<(ulong Id,int Count)>();
            foreach(var slot in BodySlots.Prepend(0u))
            {
                // 基础显示层 = 该槽位里最底层（pieceType 最小）的那一层，而不是硬编码 0：
                // 转换出来的模型（如 转换3natg8）整层编号是 1 起，硬编码 0 会让它一个部位都找不到。
                var candidates=stock.Where(p=>p.Slot==slot && (p.Body==3 || p.Body==variant)).ToArray();
                Require(candidates.Length>0,$"独立模型身形 {variant} 缺少基础部位 {slot}。");
                var layer=candidates.Select(p=>p.PieceType).Min();
                var ids=candidates.Where(p=>p.PieceType==layer).Select(p=>Hex(p.Unit)).Distinct().ToArray();
                Require(ids.Length==1,$"独立模型身形 {variant} 的基础部位 {slot} 不唯一（同一层有 {ids.Length} 个 Unit）。");
                var id=ids[0];
                var layout=Property(layouts,id.ToString("x16",CultureInfo.InvariantCulture));
                Require(Text(layout,"kind")=="independent_model","独立模型 Unit 未登记为独立布局。");
                displayHashes[id]=Digest(Text(layout,"unitPayloadSha256"));
                display.Add((id,LayoutCount(layout)));
            }
            Require(display.Select(p=>p.Id).Distinct().Count()==7,"独立头部与身体必须是分离的七个 Unit。");
            var allowed=rows.Select(p=>p.UnitAssetKey.FileId).Distinct().Order().ToArray();
            var key=required.Distinct().ToArray();
            var mask=1u << (int)variant;
            if (bodies.Any(b=>b.Required.SequenceEqual(key)))
            {
                var previous=bodies.Single(b=>b.Required.SequenceEqual(key));
                Require(previous.Display.SequenceEqual(display),"无法从同一套原生部位判断独立模型身形。");
                bodies.Remove(previous); allowed=previous.Allowed.Concat(allowed).Distinct().Order().ToArray();
                mask |= previous.Mask;
            }
            bodies.Add(new(key,allowed,display.ToArray(),mask));
        }
        // 最后一道部署期拦截已去掉（2026-12-02 用户要求）：宁可这套护甲不参与原生优先，也不让整份配置失败。
        if (bodies.Count==0) return null;
        var originals=bodies.SelectMany(b=>b.Allowed).Distinct().Order().ToArray();
        // 共享同一套基础身体的其它护甲（B-08 的 FS-38 / CE-74）：它们的 slot 2..9 Unit 也塞进 originals，
        // 运行时只收集"在场"的，且它们不在 allowedByVariant 里 —— 于是穿那套护甲时会被判成外来部件、
        // 拒绝接管，模型不会被换上。反过来说，目标护甲自己的 originals 一定在 allowed 里，不受影响。
        var foreign=new HashSet<ulong>();
        foreach (var other in kits.Where(k=>k.Kind==GameDataEquipmentKitKind.Armor && k.ItemId!=kit.ItemId))
        {
            var pieces=new uint[]{0,1}.SelectMany(v=>NativeParts(other,v)).Select(p=>p.UnitAssetKey.FileId).Distinct().ToArray();
            if (!bodies.Any(b=>b.Required.All(pieces.Contains))) continue;
            foreach (var id in pieces) if (!originals.Contains(id) && !helmets.Contains(id)) foreign.Add(id);
        }
        Require(!displayHashes.Keys.Intersect(originals.Concat(helmets).Concat(foreign)).Any(),"独立显示 Unit 占用了原生资源 ID。");
        var clips=Text(route,"animationIdsHex");
        Require(clips.Length is >0 and <=160000 && clips.Length%16==0,"独立动画资源表无效。");
        var expected=new Dictionary<AssetKey,ModNodeId> { [new(Machine,machineId)]=animation.Node };
        for (var i=0;i<clips.Length;i+=16) expected.Add(new(Clip,Hex(clips.Substring(i,16))),animation.Node);
        foreach (var id in displayHashes.Keys) expected.Add(new(UnitAssetTypeId,id),model.Node);
        var requireStock=manual ? originals.Concat(helmets).Concat(foreign).ToHashSet() : null;
        // 骨架与通道一起换：extend 路线会把扩展骨表并进显示件所在的补丁（同包，见
        // physics_bake.write_extended_skeleton）；旧构建则落在单独的 patch_2。两种都算"自播"。
        // 这些骨在原生 avatar 上没有同名骨可 link，运行时改让 display 自己播同一套状态机。
        var selfAnim=File.Exists(Path.Combine(model.Payload,ExtendedSkeletonMarker))
            || File.Exists(Path.Combine(model.Payload,"9ba626afa44a3aa3.patch_2"));
        var stockProof = includeMdl3Data && !selfAnim && avatarOverrideNodes is null
            && avatar==R294AnimatorLayout.Avatar && nativeMachine==avatar && nativePath==R294AnimatorLayout.NativePath
            ? await stockAnimator.Value.ConfigureAwait(false) : null;
        var (winner,stockUnchanged)=await VerifyWinningAsync(plan,expected,displayHashes,token,requireStock,
            new AssetKey(Machine,machineId),stockProof is not null).ConfigureAwait(false);
        var certificate="";
        if (stockProof is not null && stockUnchanged && native[0].Value.TryGetProperty("unitPayloadSha256",out var stamp)
            && stamp.ValueKind==JsonValueKind.String && stockProof.Matches(avatarCount,stamp.GetString()))
        {
            if (!animatorChecks.TryGetValue(machineId,out var verified))
            {
                verified=await stockProof.VerifyRekeyAsync(winner,expected.Keys.Where(k=>k.TypeId==Clip).Select(k=>k.FileId).ToHashSet(),token)
                    .ConfigureAwait(false);
                animatorChecks.Add(machineId,verified);
                if (!verified)
                    issues.Add(new CoreIssue(CoreIssueSeverity.Warning,"R294AnimatorLayoutMismatch",
                        $"「{Name(snapshot,model.Node)}」的独立状态机不是原生骨架兼容的引用重编号，已禁止切换该状态机。",null,model.Node));
            }
            // 0 is an explicit contradiction (not a missing legacy certificate).
            certificate=FormattableString.Invariant($",skeleton={(verified ? avatarCount : 0)}");
        }
        var bones=BoneNames(model.Payload,Text(bind,"config"));
        // 这批显示 Unit 出生时就得带 animator：部署期把 state_machine_ref 写成这套独立动画的状态机。
        // 眨眼头件自带 FSM，部署期会自动跳过（见 NativeFirstStateMachineAttachment）。
        if (selfAnim)
            foreach (var id in displayHashes.Keys)
                if (manual)
                    Require(attach.TryGetValue(id,out var attached) && attached==machineId,
                        "手动幻化不能引入未纳入部署的自播 Unit。");
                else attach[id]=machineId;
        var variables=document.TryGetProperty("variableNames",out var variableNames)
            ? variableNames.EnumerateArray().Select(x=>Token(x.GetString()??string.Empty,64)).Distinct().Take(64).ToArray() : [];
        static string Id(ulong id)=>FormattableString.Invariant($"'{id:x16}'");
        static string Q(string text)=>$"'{text}'";
        static string Array(IEnumerable<string> values)=>"{"+string.Join(',',values)+"}";
        var helmetSet="helmets="+Array(helmets.Select(h=>$"[{Id(h)}]=true"));
        // body：这套模型自己的路由片段；layout：共用的原生骨架布局（多套之间必须一致）。
        // The mapping page saves its names in the same workspace revision read by Apply.
        // Read the owner name too, because a newly imported model may not have a workspace row yet.
        var owner=VpkCustomModelFile.TryReadModel(model.Folder);
        var registeredName=registry?.ModelDefinitions.FirstOrDefault(row=>row.Key==info.Key)?.Name;
        var fallbackName=Name(snapshot,model.Node);
        var catalog=FormatCatalogFields(info.Key,registeredName,owner?.Key==info.Key ? owner.Name : info.Name,
            fallbackName,bodies.Select(b=>b.Mask));
        var body=$"id={Q(profileId)},{catalog}target={{id={Id(machineId)},machine={Q(machinePath)}{certificate}}},helmets={Array(helmets.Select(Id))},"
            +$"originals={Array(originals.Concat(foreign.Order()).Select(Id))},"
            +$"variants={Array(bodies.Select(b=>Array(b.Required.Select(Id))))},"
            +$"allowedByVariant={Array(bodies.Select(b=>Array(b.Allowed.Select(id=>$"[{Id(id)}]=true").Append(helmetSet))))},"
            +$"variantPieces={Array(bodies.Select(b=>Array(b.Display.Select(p=>FormattableString.Invariant($"{{id={Id(p.Id)},count={p.Count}}}")))))},"
            +$"bones={Array(bones.Select(Q))},variables={Array(variables.Select(Q))}"
            +(selfAnim?",selfAnim=true":"");
        if (includeMdl3Data && !manual && !selfAnim && !mdl3Models.ContainsKey(model.Node))
        {
            var sizes = bodies.SelectMany(b => b.Display).Distinct().ToDictionary(p => p.Id, p => p.Count);
            mdl3Models.Add(model.Node, new(model.Node, fallbackName, sizes));
        }
        return new(fallbackName,body,
            $"{{id={Id(avatar)},machineId={Id(nativeMachine)},count={avatarCount},machine={Q(nativePath)}}}");
        }
    }

    internal static string FormatCatalogFields(string key, string? workspaceName, string? ownerName,
        string fallbackName, IEnumerable<uint> masks)
    {
        // The selection stored by Lua must survive renames and never embed an arbitrary registry key.
        var stableKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();
        var name = !string.IsNullOrWhiteSpace(workspaceName) ? workspaceName
            : !string.IsNullOrWhiteSpace(ownerName) ? ownerName : fallbackName;
        var quoted = new StringBuilder();
        var bytes = 0;
        Span<byte> utf8 = stackalloc byte[4];
        foreach (var value in name.Trim().EnumerateRunes())
        {
            // A name is one text row. Remove embedded controls and line breaks without breaking Unicode.
            var rune = Rune.IsControl(value) || Rune.IsWhiteSpace(value) ? new Rune(' ') : value;
            var size = rune.EncodeToUtf8(utf8);
            if (bytes + size > 768) break;
            for (var i = 0; i < size; i++)
                quoted.Append('\\').Append(utf8[i].ToString("D3", CultureInfo.InvariantCulture));
            bytes += size;
        }
        return $"modelKey='model-{stableKey}',displayName='{quoted}',bodyMasks={{{string.Join(',', masks)}}},";
    }

    private static uint[] ResolveArchiveTargets(GameDataAuthoritySnapshot authority,string? archive)
    {
        if (string.IsNullOrWhiteSpace(archive)) return [];
        var matches=authority.Kits
            .Where(kit=>kit.Kind==GameDataEquipmentKitKind.Armor
                && kit.ArchiveId.Equals(archive!,StringComparison.OrdinalIgnoreCase))
            .Select(kit=>kit.ItemId).Distinct().Order().ToArray();
        Require(matches.Length==1,$"wardrobe.json 目标归档 {archive} 没有唯一原生身体护甲条目。");
        return matches;
    }

    /// <summary>一条映射目标解析出来的东西：身体护甲 + 选中的头盔自己也要能认证。</summary>
    private sealed record ResolvedTarget(uint Armor, ulong[] Helmets);

    /// <summary>
    /// 这套模型要落到哪条原生身体护甲上。
    /// <para>
    /// 目标只选到半边（仅头盔 / 仅披风）时按同一套补成身体护甲：单骨架是一整具身体，
    /// 选中头盔在语义上就是"这套装备"，补上去等价于直接选护甲，不再以"只能映射到身体护甲"拒绝。
    /// 映射页在应用时已经会补一条护甲目标；这里兜住历史协议、旧工作区与 wardrobe.json 里的半边目标。
    /// </para>
    /// <para>
    /// 解析不出来的目标**不抛穿**：作为 <c>Failures</c> 返回，由调用方按"这一条跳过 + 警告"处理，
    /// 免得一条坏目标把整份配置挡在游戏外。
    /// </para>
    /// </summary>
    private static (ResolvedTarget[] Targets, (uint Raw, string Error)[] Failures) ResolveTargets(
        GameDataAuthoritySnapshot authority,Model model,bool wildcard)
    {
        // 通配模式：映射总开关关闭时，模型对所有原生身体护甲生效。
        // 目标集合取完整装备权威索引里的全部护甲条目（每套一条），
        // 头盔由 BuildModel 按同 set/dlc 补齐，因此这里只带该条自己登记的头部 Unit。
        if (wildcard)
        {
            var all=authority.Kits
                .Where(kit=>kit.Kind==GameDataEquipmentKitKind.Armor)
                .GroupBy(kit=>kit.ItemId).Select(group=>group.First())
                .OrderBy(kit=>kit.ItemId).ToArray();
            var wildcardTargets=new List<ResolvedTarget>(all.Length);
            foreach(var kit in all)
                wildcardTargets.Add(new ResolvedTarget(kit.ItemId,NativeFirstArmorTargetResolver.HeadUnits(kit)));
            return (wildcardTargets.ToArray(),[]);
        }
        uint[] raw;
        try
        {
            raw=model.MappedTargets.Length>0
                ? model.MappedTargets
                : ResolveArchiveTargets(authority,model.ArchiveTarget);
        }
        catch (InvalidDataException error) { return ([],[(0u,error.Message)]); }
        var resolved=new List<ResolvedTarget>(raw.Length);
        var failures=new List<(uint,string)>();
        foreach(var targetItemId in raw)
        {
            uint armor;
            try { armor=ResolveArmorKit(authority,targetItemId); }
            catch (InvalidDataException error) { failures.Add((targetItemId,error.Message)); continue; }
            // 目标本身就是头盔/披风时，玩家戴着它的那只件也算"这套装备"的一部分：它的头部 Unit 一并认证。
            var kit=authority.Kits.FirstOrDefault(k=>k.ItemId==targetItemId);
            var helmets=kit is null ? [] : NativeFirstArmorTargetResolver.HeadUnits(kit);
            var existing=resolved.FindIndex(item=>item.Armor==armor);
            if (existing<0) resolved.Add(new ResolvedTarget(armor,helmets));
            // 「护甲 + 配套头盔」两条目标解析到同一件护甲时合成一条路由。
            else resolved[existing]=new ResolvedTarget(armor,
                resolved[existing].Helmets.Concat(helmets).Distinct().Order().ToArray());
        }
        return (resolved.ToArray(),failures.ToArray());
    }

    private static uint ResolveArmorKit(GameDataAuthoritySnapshot authority,uint targetItemId)
    {
        var armor=NativeFirstArmorTargetResolver.TryResolveBodyArmor(authority,targetItemId);
        if (armor is not null) return armor.Value;
        // 把"目标选错件"和"索引里没有这套护甲"分开说：前者是映射页选到了头盔/披风，后者才是索引或数据问题。
        var targetKit=authority.Kits.FirstOrDefault(k=>k.ItemId==targetItemId);
        Require(targetKit is not null && targetKit.Kind is GameDataEquipmentKitKind.Helmet or GameDataEquipmentKitKind.Cape,
            $"映射目标 ItemId {targetItemId} 没有唯一原生身体护甲条目；没有回退到旧目标。");
        throw new InvalidDataException(
            $"映射目标 {targetItemId} 是{(targetKit!.Kind==GameDataEquipmentKitKind.Helmet?"头盔":"披风")}「{targetKit.DisplayName}」，"
            +"索引里找不到同一套的原生身体护甲；单骨架只能映射到身体护甲。");
    }

    /// <summary>一组头盔 kit 的头部 Unit（去重、排序）。</summary>
    private static ulong[] HelmetUnits(IEnumerable<GameDataAuthorityKit> kits)
        => kits.SelectMany(NativeFirstArmorTargetResolver.HeadUnits).Distinct().Order().ToArray();

    private static string Name(LibrarySnapshot snapshot,ModNodeId id)
        => snapshot.Nodes.TryGetValue(id,out var node) && !string.IsNullOrWhiteSpace(node.Metadata.Name)
            ? node.Metadata.Name : id.ToString();

    /// <summary>
    /// 方案 A（同 id 覆盖主动画）包启用时，原生 avatar 的骨架实际被加宽了
    /// （骨表 90 → 115、Unit 节点 107 → 132）。路由里的 <c>avatar={id=…,count=…}</c>
    /// 是运行时 <c>owns_avatar</c> 的硬校验
    /// （<c>U.num_scene_graph_items(avatar)==route.avatar.count</c>），沿用旧的原生节点数
    /// 会让整条路由在 <c>local_avatar_layout</c> 处拒绝接手 —— 实机表现就是切到别的
    /// 单骨架模型时"骨架路由没生效"。这里读覆盖包自报的节点数。
    /// <para>
    /// 同一份原生 avatar 只能有一套覆盖真正生效：引擎按 patch 序号解析，配置页里排在后面的
    /// 那套赢。所以这里按启用顺序取**最后一份**的节点数，并对"同时启用多套"给出警告：
    /// 否则切到另一个模型时，路由用 A 的节点数、实际生效的是 B 的骨架，整套路由静默失效。
    /// </para>
    /// </summary>
    private static (int? Count, string? Conflict) AvatarOverrideNodeCount(
        LibrarySnapshot snapshot, IEnumerable<(ModNodeId Id, string Folder)> enabled)
    {
        var found = new List<(ModNodeId Id, int Count)>();
        foreach (var (id, folder) in enabled)
        {
            var marker = Path.Combine(folder, "avatar-override.json");
            if (!File.Exists(marker))
                continue;
            JsonElement doc;
            try { doc = Read(marker); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { continue; }
            // 只认"覆盖的就是原生 avatar"的那一份：覆盖别的 id 与路由骨架布局无关。
            if (!doc.TryGetProperty("sameIdOverride", out var heap)
                || heap.ValueKind != JsonValueKind.Object
                || !heap.TryGetProperty("4d1c334d294dfa97", out _)
                || !doc.TryGetProperty("unitNodeCount", out var nodes)
                || !nodes.TryGetInt32(out var value)
                || value is < 20 or > 4096)
                continue;
            found.Add((id, value));
        }
        if (found.Count == 0) return (null, null);
        var winner = found[^1];
        if (found.Count == 1) return (winner.Count, null);
        var names = string.Join("、", found.Select(item => $"「{Name(snapshot, item.Id)}」{item.Count} 节点"));
        return (winner.Count,
            $"同时启用了 {found.Count} 套「单骨架动画替换主动画」包：{names}。"
            + $"它们覆盖的是同一个原生 avatar，只有配置页里排在最后的一套（「{Name(snapshot, winner.Id)}」）生效；"
            + "骨架路由已按它取节点数。要切到另一套请只启用那套，或把它排到后面——"
            + "两套同时启用时，切到别的模型会看到外观与动作对不上。");
    }
    internal static GameDataAuthorityPiece[] NativeParts(GameDataAuthorityKit kit,uint body) => kit.Pieces
        .Where(p=>p.Slot is >=2 and <=9 && p.UnitAssetKey.TypeId==UnitAssetTypeId && p.UnitAssetKey.FileId!=0 && (p.RawBodyType==body || p.RawBodyType==3)).ToArray();

    private static async ValueTask<(PatchTocEntry Machine,bool StockUnchanged)> VerifyWinningAsync(ApplyPlan plan,
        IReadOnlyDictionary<AssetKey,ModNodeId> expected,IReadOnlyDictionary<ulong,string> digest,CancellationToken token,
        IReadOnlySet<ulong>? requireStock,AssetKey machine,bool checkStock)
    {
        var scanner=new PatchTocScanner();
        var stockUnchanged=true;
        var winners=new Dictionary<AssetKey,(DeploymentPatchMapping Map,PatchTocEntry Entry)>();
        foreach(var map in plan.PatchMappings.Where(m=>m.SidecarKind==PatchSidecarKind.Base).OrderBy(m=>m.TargetPatchIndex))
            foreach(var e in await scanner.ScanEntriesAsync(map.SourcePath,token).ConfigureAwait(false))
            {
                if (requireStock is not null && e.AssetKey.TypeId==UnitAssetTypeId && requireStock.Contains(e.AssetKey.FileId))
                    throw new InvalidDataException(
                    $"手动幻化原生 Unit {e.AssetKey.FileId:x16} 已被启用的模组补丁覆盖。");
                if (checkStock && R294AnimatorLayout.Protected.Contains(e.AssetKey)) stockUnchanged=false;
                if (!expected.ContainsKey(e.AssetKey)) continue;
                if (winners.TryGetValue(e.AssetKey,out var prev))
                    Require(prev.Map.ArchiveHex16==map.ArchiveHex16 && prev.Map.TargetPatchIndex<map.TargetPatchIndex,"独立资源存在跨归档或重复冲突。");
                winners[e.AssetKey]=(map,e);
            }
        foreach(var (key,node) in expected)
        {
            Require(winners.TryGetValue(key,out var w) && w.Map.NodeId==node && w.Entry.TocDataSize>0,
                $"独立资源 {key.FileId:x16} 不属于当前配置的目标模型/动画，或未加到最终部署计划。");
            if (key.TypeId!=UnitAssetTypeId) continue;
            await using var f=File.OpenRead(w.Map.SourcePath);
            Require(w.Entry.TocDataSize<=8*1024*1024,"独立 Unit 超过布局核对上限。");
            f.Position=checked((long)w.Entry.TocDataOffset);
            var bytes=new byte[w.Entry.TocDataSize]; await f.ReadExactlyAsync(bytes,token).ConfigureAwait(false);
            Require(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).Equals(digest[key.FileId],StringComparison.OrdinalIgnoreCase),
                $"独立 Unit {key.FileId:x16} 的最终布局与动画登记不同。");
            VerifySidecar(plan,w.Map,PatchSidecarKind.GpuResources,w.Entry.GpuResourceOffset,w.Entry.GpuResourceSize);
            VerifySidecar(plan,w.Map,PatchSidecarKind.Stream,w.Entry.StreamOffset,w.Entry.StreamSize);
        }
        return (winners[machine].Entry,stockUnchanged);
    }

    private static void VerifySidecar(ApplyPlan plan,DeploymentPatchMapping map,PatchSidecarKind kind,ulong offset,uint bytes)
    {
        if (bytes==0) return;
        var side=plan.PatchMappings.SingleOrDefault(p=>p.ArchiveHex16==map.ArchiveHex16 && p.TargetPatchIndex==map.TargetPatchIndex && p.SidecarKind==kind);
        Require(side is not null && side.NodeId==map.NodeId,"独立模型缺少同源的 GPU/Stream 数据。");
        var size=(ulong)new FileInfo(side!.SourcePath).Length;
        Require(offset<=size && bytes<=size-offset,"独立模型 GPU/Stream 数据区间越界。");
    }
    private static string[] BoneNames(string folder,string name)
    {
        Require(name=="single-config.toml","骨骼连接配置名不符。");
        var path=Path.Combine(folder,name);
        Require(new FileInfo(path).Length<=1_048_576,"骨骼连接配置过大。");
        return File.ReadLines(path).SkipWhile(line=>line.Trim()!="[bone_offsets]").Skip(1)
            .TakeWhile(line=>!line.TrimStart().StartsWith('[')).Select(line=>line.Split('=',2))
            .Where(parts=>parts.Length==2 && Regex.IsMatch(parts[0].Trim(),"^[a-z][a-z0-9_]{0,63}$"))
            .Select(parts=>parts[0].Trim()).Distinct().Take(192).ToArray();
    }
    private static JsonElement Read(string path)
    {
        try
        {
            Require(new FileInfo(path).Length<=4*1024*1024,"原生优先布局登记过大。");
            using var file=File.OpenRead(path); using var json=JsonDocument.Parse(file); return json.RootElement.Clone();
        }
        catch (JsonException e) { throw new InvalidDataException("无法解析原生优先布局登记："+Path.GetFileName(path),e); }
    }
    private static JsonElement Property(JsonElement o,string n) => o.ValueKind==JsonValueKind.Object && o.TryGetProperty(n,out var p)
        ? p : throw new InvalidDataException("原生优先登记缺少字段："+n);
    private static string Text(JsonElement o,string n) => Property(o,n) is {ValueKind:JsonValueKind.String} v
        ? v.GetString()! : throw new InvalidDataException("原生优先登记字段不是字符串："+n);
    private static int LayoutCount(JsonElement e) => Property(e,"count").TryGetInt32(out var count) && count is >= 20 and <= 2048
        ? count : throw new InvalidDataException("独立或原生骨架的节点数无效。");
    private static ulong Hex(string s) => s.Length==16 && ulong.TryParse(s,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out var id) && id!=0
        ? id : throw new InvalidDataException("原生优先资源 ID 无效。");
    private static string Digest(string s) => s.Length==64 && s.All(Uri.IsHexDigit) ? s : throw new InvalidDataException("Unit 布局摘要无效。");
    private static string Token(string s,int max) => s.Length>0 && s.Length<=max && Regex.IsMatch(s,"^[a-zA-Z0-9_/-]+$")
        ? s : throw new InvalidDataException("骨架配置标识非法。");
    private static void Require(bool ok,string message) { if (!ok) throw new InvalidDataException(message); }
}
