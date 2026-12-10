# HD2ModManager_branch — r29 分支源码仓库

本目录既是 HD2ModManager 的 **r29 分支源码仓库**（`HD2ModManager/`、`HD2ModCore/` … 全部工程在根目录），
也是分支的本地迭代工作区：r27/r29 物理运行时与"发现目标后再更换 unit / 骨架"的换甲逻辑都在这里。

- 分支：`HD2ModManager_branch`（**独立历史**，与 `master` 无共同祖先，不能直接发 PR 合并）
- 远端：`origin` = `https://github.com/Hesh233/HD2ModManager.git`
- 入库口径：**只收源码**。管理器安装目录、构建暂存、回放模板、Python 运行时二进制留在本机，见 [版本控制与不入库文件](#版本控制与不入库文件)。

当前状态：**源码可 `dotnet publish`（已离线验证）；未实机、未部署。**

## 版本口径（重要）

用户所说的"1.3 版本管理器"在本机唯一对应：

- `I:\HD2SDK-CommunityEdition\anim_batch_mod\HD2ModManager\managerLocalTest\非运行文件\打包输出\HD2ModManager 自定义骨架版本1.3 眨眼动画 支持动作mod blender插件开发支持@肝败吓疯.zip`
- 包内 `PACKAGE-README.txt` 自述为 `1.5.17 / Full / win-x64`，GUI 显示"骨架修复1.01"。
  即：**文件名带 1.3，内部二进制是 1.5.17**。本分支按该本地包作为"1.3 管理器"来源，未做版本改写。
- 配套物理运行时：R27 `2.3.27-release`（原版格式兼容），源来自
  `...\HD2ModManager\outputs\r27-original-format-20261129`。管理器 1.3 包内还带
  `r27-noscan-release.json` / R27-NOSCAN 配套（`2.3.27-release.noscan.2`，已适配 108 节点原生 avatar）。

如这里的"1.3"另有所指，请指出正确包路径；替换入口只需改 `tools/setup_local_env.py` 的 `MANAGER_ZIP`。

## 目录

| 路径 | 内容 |
|---|---|
| `HD2ModManager/` `HD2ModCore/` `HD2ModAdaptation/` `HD2ModCli/` `HD2SourceModel/` `HD2SourceMigration/` `HD2GameItemAssets/` `Decryptor/` | r29 管理器源码工程（csproj 齐全，可直接 publish/编译） |
| `HD2PhysBoneCompat/` `HD2RuntimeArmorOverride/` | 物理运行时与被 `HD2ModCore.csproj` 以 `EmbeddedResource` 打包的护甲 Lua/资源 |
| `*.Tests/`、`WpfApp1.sln` | 单元测试工程与解决方案 |
| `tools/native-python/anim_batch_mod/` | 内置 Python 动画处理链，publish 时整包随程序（`runtime/`、`presets/single-normal-reference/playback.zip` 与 `presets/native-v15/arm-reference.patch_0` 不入库） |
| `manager/HD2ModManager/` | 本机 1.3 命名管理器的安装目录（编译产物 + 运行时配套，约 400 MB，**不入库**） |
| `runtime/r27/` `runtime/r29/` | R27/R29 物理运行时源码、正式 bundle、离线测试、证据 |
| `src/armor_target_retarget.lua` | 本分支换甲逻辑：发现目标 → 稳定两拍 → 产生 unit/骨架重绑计划 |
| `tools/normalize_branch_mod.py` | 仅清理旧版本遗留的直接 rekey `Overwrite/`；当前原生优先导入不再生成替换 patch |
| `tests/` | Lua 5.1 / LuaJIT 2.1 离线回归、B2 适配器重绑验证与引擎桩 |
| `docs/` | 设计、取证与发布记录（上游整目录 `.gitignore`，本分支用 `git add -f docs` 收录） |
| `outputs/` | 构建暂存（`manager-build`）、产物、回执；不入库 |

## 编译并更新本机管理器

```bat
rem 源码根 = 本目录；暂存 = outputs\r29-native-first-mod-appearance-20261210\manager-build
manager\HD2ModManager\Build-Update-BranchManager.bat
```

脚本行为（`Build-Update-BranchManager.ps1`）：

- `-SourceRoot` 默认 **本仓库根**（`HD2ModManager\HD2ModManager.csproj` 所在处），由 `.bat` 显式传入；
- `-StageDirectory` 为 `outputs\r29-native-first-mod-appearance-20261210\manager-build`，`dotnet publish` 先落到临时目录，再整体拷进暂存；
- 只把编译产物（`*.dll/*.exe/*.json/zh-CN/runtimes\win-x64\native`）按哈希差异回写安装目录，`config` `data` `cache` `logs` `运行时配套` `settings.json` 等用户目录一律不动；
- 构建前 csproj 会校验 `presets/single-normal-reference/playback.zip` 的 SHA256（必须 `5DF2F22B…DDC5A`）与 `runtime/python.exe`，缺任一项直接拒绝发布。

## 版本控制与不入库文件

口径：**只留源码与构建必需资源**。被排除的文件全部留在本机磁盘上，构建链照旧可用，只是不进 git。
入库体量 2008 文件 / 53.0 MB（单文件最大 4.95 MB，无二进制，7-Zip 除外）。

| 不入库 | 原因 / 体积 |
|---|---|
| `manager/` | 管理器安装目录，约 400 MB 编译产物与运行时配套 |
| `outputs/` | 构建暂存与回执（`manager-build` 约 2 GB） |
| `runtime/` | 物理运行时证据、bundle、离线测试（26 MB，本分支的取证目录，不是管理器源码） |
| `docs/` | 设计/取证记录（上游整目录忽略；本分支同样不入库） |
| `projects/` | 测试工程样本与 release 包 |
| `tools/` 下的探针/审计/快照脚本与支撑 dll | 只保留构建、打包、发布真正会调用的入口（见下） |
| `*.dll` `*.exe` `*.pyd` `*.zip` `*.pdb` | 一律不入库，含 CPython 运行时（25 MB）与打包支撑 dll；**唯一例外** `HD2ModManager/ThirdParty/7zip/`（`SevenZipArchiveExtractor` 依赖，随产品交付） |
| `presets/single-normal-reference/playback.zip`、`presets/native-v15/arm-reference.patch_0` | 307 MB / 330 MB，均由 `tools/BuildNativeRuntime.ps1` 或旧包恢复 |

`tools/` 白名单（其余全部排除）：`BuildNativeRuntime.ps1`、`PublishRelease.ps1`、`build_native_b23_108.py`、
`check_animation_config.py`、`check_attachment_profile.py`、`manager-packaging/`、`ManagerPackageSupport/`、
`native-python/`，以及被 `README`/`AGENTS.md`/`PublishRelease.ps1`/csproj 实际引用的
`ReleasePackageReadme.md`、`setup_local_env.py`、`build_branch_patch.py`、`verify_branch_artifact.py`、
`normalize_branch_mod.py`、`package_source_bundle.py`、`repack_native_b23.py`、`test_runtime_companions.py`、
`verify_production_b3.py`、`prepare_native_v11.py`、`audit_test06_vrd_skirt.py`。

克隆到新机器后，缺的文件按顺序恢复：`tools/BuildNativeRuntime.ps1`（Python 运行时 + `playback.zip`），
`presets/native-v15/arm-reference.patch_0` 从上游管理器包或旧仓库拷入；`docs/`、`runtime/`、`projects/`
只在本地取证时才有意义，不需要克隆。

## 快速开始

```bash
# 1) 重建最小本地环境（可选；默认已生成）
python tools/setup_local_env.py

# 2) 换甲逻辑离线回归（需要带 lupa 的 Python 3.11）
F:/TOOLS/python3.11/python.exe tests/test_armor_target_retarget.py
F:/TOOLS/python3.11/python.exe tests/test_branch_adapter_bind.py

# 3) 从现有 R27 bundle 构建 B2 开发候选（先于自动安装注入适配器）
F:/TOOLS/python3.11/python.exe tools/build_branch_patch.py

# 4) 校验本分支产物
F:/TOOLS/python3.11/python.exe tools/verify_branch_artifact.py

# 5) 打包源码与文档
python tools/package_source_bundle.py
```

详见 [迭代与打包](docs/iteration-and-packaging.md) 和 [换甲逻辑设计](docs/armor-retarget-design.md)。

## 边界

- 当前原生优先单骨架的 `VpkRekeyService` 在导入时**不改写** `Overwrite/` 原护甲 patch：只把目标写进
  `wardrobe.json`，把真实模型登记进护甲映射工作区配置（`armor-registry.workspace.json`），等待手动应用；
  原生导入仍走原来的目标 ItemId 映射逻辑。`tools/normalize_branch_mod.py` 只处理旧 DLL 留下的 rekey 覆盖。
- 离线眨眼必须绑定**实际部署**的单骨架载荷（`sectional/`），不是导入期的 `Overwrite/` rekey 层；
  历史产物可用 `outputs/blink-native-first-rebake-20261202/` 的方式重烘，这会改 blink 资源 ID，需要重新应用配置。
- B2 适配器在 R27 自动安装**之前**注入；`bind_unit` 真实释放目标 owner 的旧物理会话并置
  `fillPending`，由 `tryAttach` 用新发现的护甲 Unit + 该玩家 avatar 骨架重挂；其他玩家会话不动。
- 没有使用 `spawn_unit`、`Mesh.visibility`、`set_model`、`bodygroup` 等护甲直接替换路径；
  patch 不被运行时改写。
- 真实游戏的物理运行时必须换成 B2 包（`outputs/branch-r27-b2-20261201/`），仅靠管理器打包出的
  动画 Mod 不含这段 Lua。
- 队友与本地玩家各自维护会话；任何人换甲都不会短路其他玩家的换甲逻辑。
- 构建回执中的 `gameTested=false`、`deployed=false` 不会被文档措辞覆盖。
