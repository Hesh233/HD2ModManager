# 管理器正式打包工具

## 当前正式基线：R27 免扫描 Chef

Full 默认固定为 `managed-r27-physics-runtime`（`2.3.27-release.noscan.1`）。来源是安装目录内 `运行时配套/r27-noscan-runtime.zip` 和其发布记录；Full 内仍以 `运行时配套/物理运行时.zip` 交付。打包同时校验对应 Core 协议、ZIP/资源哈希及 4 MiB 单 Lua 资源上限。

仅保留一个物理配套和 Chef。单骨架先做设置同步；原版无需回写。两条路线都必须由此版管理器「应用到游戏」，然后重启游戏；手动覆盖后必须重新应用。Lua 不枚举补丁，仍会定点读配置和验证已登记 Unit；Chef 自己的加载发现不变。

## 上一版保留记录：R24 Chef

GUI **1.5.17**、骨架修复 **1.01**、`skeleton-test`、`selfUpdatesEnabled=false` 保持不变。R24 是用户已接受的独立 Chef 配套，不借此升级通用 Core/修复程序集的版本语义。

默认 Full 仅有一个 `productionArtifacts`：`accepted-r24-physics-runtime`。安装内固定路径为 `运行时配套/物理运行时.zip`，addonId 仍为 `mods/hd2modmanager/physbone`；不按日期、文件名模糊匹配或最大版本找包，也不从通用 Core 重新导出它。

唯一接受来源：`outputs/r24-release-20261125/delivery/[R24]Chef-原生参数正式版.zip`。主代理先逐字节复制到实际管理器配套目录，打包工具只读验证并原样纳入 Full。

| 项目 | 固定值 |
| --- | --- |
| ZIP SHA-256 | `8071426573fc6bf3bf562ce274f595bef45503d97811f401915e3cf345328820` |
| node Guid | `22a21b12-5746-56e0-9e7b-970a1e48093e` |
| physical | `2.3.22-release` |
| VRD | `2.3.21-test.r18-config-split` |
| avatar | `1.7.4-release` |
| 历史 compatibility 绑定 | `1.3.13-test.r9-cohort`（不是 R24 compat 2.3.22） |
| patch SHA-256 | `5a2552af74c2375dfb4b7053eb0402aa7b658c58a7114506fdb5da700468aea1` |
| 源归档 SHA-256 | `dc799f443758cfdbff03b2505babcf87137abdf916d95d181b684d2c2c3a9d5c` |

内层 ZIP 保持原有 `[R24]Chef-原生参数正式版/` 目录前缀，共 **4 条目**：node `manifest.json`、一个 `9ba626afa44a3aa3.patch_0`、空 `.stream` 与空 `.gpu_resources`。patch 共 **8 个 Lua 类型资源**：3 addon + 5 r18cfg（avatar/physics/rules/legacy/catalog）。

5 个配置资源是已归档版本的原字节快照，不能编造新模型 profile 或要求 R15 的 `test01/test07-profile.json`。新模型/bind/effective 配置变化需使用自身真实来源生成匹配配套；本工具不会重烘、改 Lua、改现库 profile 或自动游戏部署。

## 安装 metadata 契约

Full 必须白名单携带：

- `运行时配套/formal-physics-release.json`：`schema=1`、`status=USER_ACCEPTED_R24_CHEF`、`acceptedByUser=true`、`revision=r24`、`packageFileName=物理运行时.zip`，以及固定 ZIP/node/versions/patch/sourceArchive SHA、完整 `addons`/`configResources`、`acceptedLuaBytesPreserved=true`、`modelOrAnimationRebaked=false`。
- `运行时配套/r24-release-manifest.json`：`schema=1`、同一 status、`formalReleaseSha256`、固定 `formalZipSha256`/node/versions、`resourceCount=8`。
- `anim_batch_mod/build-info.json` 的 `acceptedChefPhysicsCompanion`：同一 R24 status、`zipSha256` 与三项 `versions`。该身份独立于通用 Core 的物理/compat 与 skeleton-repair 基版本。

metadata 的文件 SHA **不写成 verifier 常量**。源码清单当前 pin 来自实际已验证 metadata；`Sync-ManagerPackaging.ps1` 会先验证实际 ZIP/metadata/build-info，然后重新计算两个 metadata 文件的 SHA 并 pin 到目标打包清单。允许正确 metadata 的说明/格式更新，不允许旧 R15 status、错误 SHA、版本或资源数量被重新贴签。

## 同步实际 BAT 调用链

`Sync-ManagerPackaging.ps1` 只同步安装目录的 `Package-HD2ModManager.bat` 与 `非运行文件/打包工具`，包括 R24/R15 gate、最终 ZIP verifier、清单和说明。默认 dry-run；正式同步由主代理执行。

```powershell
& .\tools\manager-packaging\Sync-ManagerPackaging.ps1 -InstallationRoot "实际管理器目录" -Apply -BackupRoot "已存在的备份目录"
```

源/目标/备份路径必须先全部预检，拒绝链接目录或文件；旧文件按 SHA 备份。默认保留已有 `生成链版本.txt`，只有明确授权才传 `-IncludeStaticSupport`。不复制 Core/GUI、根/随包 config、settings、用户库或模型 profile。两个中文 PowerShell 脚本均保持 **UTF-8 BOM**，确保实际 BAT 使用 Windows PowerShell 5.1 时正确解析。

## 打包与门禁

实际 `Package-HD2ModManager.bat` 默认 Full，并保留参数/退出码。`-CheckOnly` 不写 ZIP；`-Mode Startup` 不含 CLI/动画参考/独立物理包，只是启动依赖诊断版。文件总数以白名单及本轮报告为准，不用历史固定数量冒充当前清单。

Full 依旧保留依赖白名单、配置/preset、B3 1.0.19 / FP Source 1.0.1、生产 repair policy、真实 bind/contacts/FK 和消费者来源门禁；不关闭既有验证。`companion-check` 使用待打包的真实 Core/Python，不把模型专属测试 ZIP 当生产模板。用户根配置及后续自定义须完整保留，动画配置长期规则不因 R24 改变。

新增 `verify_r24_artifact.py` 是只读标准库 gate：完整 CRC、安全路径/去重/四条目、一种 Lua 类型/八条记录、资源 ID、范围不重叠、`uint32 length@0 / uint32 version=2@4 / code@8`、**每项 envelope ≤4 MiB**、全部源码字节数/SHA、三 addon module prefix/版本、patch SHA、node/接受 metadata/build-info 对齐；不执行 Lua。

```powershell
python tools/manager-packaging/verify_r24_artifact.py --zip "实际物理运行时.zip" --release "formal-physics-release.json" --manifest "r24-release-manifest.json" --build-info "实际build-info.json"
python tools/manager-packaging/verify_manager_package.py "完整包绝对路径.zip" --report "验证报告绝对路径.json"
```

最终 ZIP verifier 读回所有外层 CRC/长度/SHA，再把**实际嵌套 ZIP 字节**交给同一 R24 gate；不以 metadata 声明代替 payload 检查。报告明确标记 `acceptedFormalR24Companion`、`nestedLuaResources=8`，并且不称 Chef 包由通用 Core 导出。可加 `--protected` 校验 `{绝对路径: SHA-256}` 保护清单。

`-OutputDirectory` 可指定独立输出目录；全部祖先必须是真实目录，仅允许清理本轮 `.physics-GUID` 工作目录。新装路径清空、遗留 Lua/boot 安全值关闭；不会重新提供已移除的 GUI 内置 Lua/boot 控件或自动安装运行时。需要兼容外部加载器及带参数的角色 patch，只启用一份物理配套；部署/重启由用户决定。

## 有界回归与历史分支

本轮定向回归：`python -B -X utf8 tools/test_r24_packaging_guard.py`，使用真实 R24 archive 与实际 stage metadata、坏 SHA/count/旧版本/framing 夹具和小型外层读回夹具；证据位于 `outputs/manager-r24-formal-release-20261125/tests-packaging/`。不执行 BAT、solver/replay/Lua 编译或全库测试。

历史 `accepted-r15-physics-runtime`（R15 三资源/profile 严格 gate）、`accepted-r10-physics-runtime` 和通用 `physics-runtime` 的校验实现保留，仅用于显式历史清单，绝不自动选择为当前默认来源。安装内旧 schema 1 整理工具不能重建 schema 2 清单或覆盖本目录的新来源说明。
