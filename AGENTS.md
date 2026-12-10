# 项目协作记忆

> **这份文件只放「现在还要遵守的东西」。**
> 逐次发布记录（2026-10-26 起共 107 条）已迁到
> [`docs/agent/agents-history-20261126.md`](docs/agent/agents-history-20261126.md)，
> 因为本文件每次会话都会被注入上下文，1,351 行的历史记录会把约定本身淹掉。
> 要追「某一轮到底改了什么」，去历史档按日期或索引找；日常只读下面几节。

---

## 1. 现行工程约定

### 构建与测试

| 目的 | 命令 |
|---|---|
| 全解决方案编译 | `dotnet build WpfApp1.sln`（.NET 10；管理器/CLI 目标 `net10.0-windows`，多数测试工程目标 `net8.0`） |
| 全解决方案测试 | `dotnet test WpfApp1.sln` |
| 单个工程测试 | `dotnet test HD2ModCore.Tests/HD2ModCore.Tests.csproj` |

**测试夹具依赖**：`HD2SourceMigration.Tests.SingleVrdIsolationTests` 的 2 条用例读
`outputs/vrd-analysis-20261107/vpk-extract/*.mdl`。`outputs/` 被清理后这 2 条会以
`DirectoryNotFoundException` 失败——这是夹具缺失，不是回归。

### 官方 Python 运行时（构建前置）

- 路径：`tools/native-python/anim_batch_mod/runtime/python.exe`；
- 生成：`pwsh tools/BuildNativeRuntime.ps1`；
- `HD2ModManager.csproj` 的 `ValidateAnimationConfigurationBaseline` 目标会在
  `PrepareForBuild;Publish` 前强制检查它存在，缺失直接编译失败。

### 构建期 / 发版期两道 Python 门禁

| 门禁 | 位置 | 作用 |
|---|---|---|
| `check_animation_config.py` | csproj + `PublishRelease.ps1` | 源 `config.toml` 与随包默认值的漂移 |
| `check_attachment_profile.py` | csproj + `PublishRelease.ps1` | 运行时文件哈希、修复策略版本、物理路线源文件哈希/版本 |

`check_attachment_profile.py` 现在用 `--source-root HD2PhysBoneCompat\src` 指定物理源根；
`--source-policy` 作为旧参数保留（策略文件不存在时自动跳过漂移比对），不要改回指向
`HD2PhysBoneCompat\src\production\attachment_repair_policy.json`。

### 发版

| 目的 | 命令 |
|---|---|
| 正式打包 | `pwsh tools/PublishRelease.ps1`（产出 Full ZIP） |
| 打包件校验 | `pwsh tools/manager-packaging/Package-Manager.ps1 -CheckOnly` |
| 本地测试打包 | `managerLocalTest\Package-HD2ModManager.bat`（安装根即该目录，支持 `-CheckOnly` 等参数） |
| 本地编译并更新测试管理器 | `managerLocalTest\Build-Update-Manager.bat`（发布仓库当前源码 → 更新该安装目录；保护设置/库/数据；自动同步打包工具并跑 `-CheckOnly`） |

打包允许清单在 `tools/manager-packaging/package-manifest.json`；新增随包文件必须同时登记，
否则校验会以 "Manifest is outdated" 失败。

**`managerLocalTest/` 是本地测试打包工程目录**：2026-11-26 由
`outputs/native-v34-b23-integrated-20261105/manager-1.0.7` 全量迁入（约 29G），整目录已被
`.gitignore` 忽略。只用于本地打包/校验，不是交付产物；正式发布件仍走 `outputs/` 与 `delivery/`。

---

## 2. 硬约束（踩过坑的，别绕）

1. **patch 单 Lua 资源上限 4 MiB**（`MAX_LUA`，含 8 字节版本前缀）。物理节点 Lua 曾到 4,191,656 B，
   只剩约 2.6 KB 余量；不要再往里内嵌数据。
2. **`source-skeleton.json` 只搬运、不重构建。** `VpkPayloadCollector` 必须继续把它拷进暂存区
   （存量 Mod 可能带），但 `NativeSkeletonRebuildPlan.FromPayload` 遇到双骨架载荷会**抛错**，
   不允许静默降级成原版格式。
3. **双骨架路线已整条删除**（2026-11-26）。`VpkImportRoute` 只剩 `OriginalFormat` / `SingleSkeleton`；
   `--source-skeleton`、B3 配套包导出、挂点修正 Lua（`LuaAddonCatalog.AttachmentFix`）均不存在。
   历史专题文档已加 `⛔ 状态（2026-11-26）` 封存壳，不要照那些文档改代码。
4. **Python 侧与 C# 侧不同批退役**：本轮只停 C# 调用，`anim_batch_mod/*.py` 与
   `HD2PhysBoneCompat/src/production/` 下的 8 个历史资源**暂未删除**（仍被
   `tools/test_runtime_companions.py`、`tools/verify_production_b3.py` 等脚本读取）。
   要动它们必须连带处理这些脚本。
5. **助手侧不做的事**：不自动部署到游戏、不写用户库/profile/settings、不重启或强关管理器、
   不执行 Git 提交。用户没明确要求时，产物只落到 `outputs/` 与 `delivery/`。
6. **`docs/` 不在 Git 里**（`.gitignore` 整目录忽略）。删文档前必须先压缩到
   `outputs/_backup/<批次>/`，否则不可恢复。
7. **离线眨眼的"认证供体"不能按归档名或 `unknown1` 识别**（2026-12-08）。`unknown1` 是归档内偏移，
   游戏更新换包必变；配方用 `archives[]` 列候选，骨骼只认证派生 helper Bones 载荷
   （`boundTocSha256`），状态机认证完整 TOC。新增供体照此办理，详见
   `docs/agent/offline-blink-donor-identity-20261208.md`。

---

## 3. 现行发布基线（2026-11-26）

| 件 | 版本 | 状态 |
|---|---|---|
| 管理器 | `1.5.17-skeleton-test-1.01` | 现行；自更新停用保留 |
| `physical` | `2.3.24-release`（R25） | 已发布，但 2026-11-25 被用户否决（前发反向未修好） |
| `physical` 演进候选 | `2.3.25-test.r25r2-anchor-axis`（R25-R2） | **待实测**：改用源轴 + anchor 绑定系，未部署 |
| `physical` 正式 Full | `2.3.27-release.noscan.1`（初版 R27 派生） | 管理器同步，Lua 免扫描；离线验证，待实机 |
| `physical` 调度优化 | `2.3.28-release.1`（R28，基于 R27-R2） | **待实测**：功能等价，只砍重复回调/全扫/线性成员检查；离线 A/B 逐浮点相同，未部署 |
| `physical` 历史 | `2.3.22-release`（R24） | 上一条用户验收通过的基线 |
| `avatar` | `1.7.4-release`（R24） | 现行 |

对应细节：`docs/agent/test01-front-hair-r25-r2-20261125.md`（R25-R2）、
`docs/agent/manager-r24-formal-release-20261125.md`（R24）、
`docs/agent/physical-r28-scheduling-20261203.md`（R28）、
历史档第 1、2、3 条（2026-11-25 的三次交付）。

---

## 4. 目录地图

| 路径 | 说明 |
|---|---|
| `HD2ModManager/` | WPF 主程序（界面、导入编排、VPK 决策） |
| `HD2ModCore/` | 打包内核（patch 读写、Lua addon、骨骼资源） |
| `HD2SourceModel/` `HD2SourceMigration/` | MDL 解析与骨架迁移（单骨架路线内核） |
| `HD2ModAdaptation/` | 跨护甲重建（Canonical 管线） |
| `HD2ModCli/` | `hd2mod.exe` CLI（`vpk2patch` 等） |
| `HD2PhysBoneCompat/` | 物理 Lua 源码；`src/production/` 为历史副本 |
| `tools/` | 构建工具、校验脚本、冒烟工程（多数不在 `WpfApp1.sln` 内，需单独 `dotnet build`） |
| `docs/` | 文档（**不入 Git**）；现行架构口径见 `docs/agent/sectional-compile-base-20261108.md` |
| `outputs/` `delivery/` | 产物与留档；`outputs/_backup/` 存删除前压缩包 |
| `managerLocalTest/` | 本地测试打包工程（原 `outputs/native-v34-b23-integrated-20261105/manager-1.0.7`）；已 gitignore，不入 Git、非交付件 |

---

## 5. 记录约定

- 新的一次交付/排查完成后，**写给对应主题文档**（`docs/agent/<主题>-<日期>.md`），
  不要继续往本文件追加长条目；
- 本文件只改第 2、3 节里确实变了的东西（版本号、约束、门禁命令）；
- 历史条目归档见 `docs/agent/agents-history-20261126.md`（107 条，倒序，带索引表）。
