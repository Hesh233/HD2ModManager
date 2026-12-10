"""把历史遗留的 rekey 覆盖层规范化为“意图模式”（不是当前导入主流程）。

当前原生优先单骨架（VpkRekeyService 早退）在导入时**不会**写 Overwrite/ 替换 patch：
它只把目标护甲登记进 wardrobe.json，并把真实模型登记到护甲映射工作区配置，等待
手动应用/部署；原生导入仍走原来的目标 ItemId 映射逻辑。因此本脚本只用于处理
旧版本或用旧 DLL 导入后留下的 rekey 产物：
  - 删除 Overwrite/ 中由 rekey 生成的替换 patch、gpu_resources、stream 与标记；
  - 保留 wardrobe.json 中的 targetArmorArchiveId / targetArmorName（目标护甲意图）；
  - 保留 sectional/ 里的原模型 patch 与单骨架配置；
  - 运行时由分支 R27 Lua 发现目标后重绑 unit / 骨架。

用法：
  python tools/normalize_branch_mod.py <modDir> [--receipt <json>]
"""
from __future__ import annotations

import argparse
import hashlib
import json
import shutil
from pathlib import Path

MARKER = ".hd2-vpk-rekey-overwrite"
BACKUP_SUFFIX = ".branch-rekey-backup"


def sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def normalize(mod_dir: Path, receipt: Path | None) -> dict:
    mod_dir = mod_dir.resolve()
    if not mod_dir.is_dir():
        raise NotADirectoryError(mod_dir)
    overwrite = mod_dir / "Overwrite"
    wardrobe = mod_dir / "wardrobe.json"
    if not wardrobe.is_file():
        raise FileNotFoundError(f"{mod_dir}/wardrobe.json 不存在；无法确认目标护甲意图")

    state = json.loads(wardrobe.read_text(encoding="utf-8"))
    target = state.get("targetArmorArchiveId")
    if not target:
        raise ValueError("wardrobe.json 没有 targetArmorArchiveId；分支流程需要明确的目标护甲意图")

    removed: list[dict] = []
    if overwrite.is_dir():
        backup = mod_dir.parent / (mod_dir.name + BACKUP_SUFFIX)
        if backup.exists():
            shutil.rmtree(backup)
        backup.mkdir(parents=True)
        shutil.copytree(overwrite, backup / "Overwrite")
        for path in sorted(overwrite.rglob("*")):
            if not path.is_file():
                continue
            is_rekey = path.name == MARKER or path.name.endswith(".patch_0") or path.name.endswith(".patch_1") \
                or path.name.endswith(".patch_0.gpu_resources") or path.name.endswith(".patch_1.gpu_resources") \
                or path.name.endswith(".patch_0.stream") or path.name.endswith(".patch_1.stream") \
                or path.name == "sections.json"
            if not is_rekey:
                continue
            removed.append({"path": str(path.relative_to(mod_dir)).replace("\\", "/"), "sha256": sha(path)})
            path.unlink()
        # 空目录不留；保留其它用户文件
        if not any(overwrite.iterdir()):
            overwrite.rmdir()

    result = {
        "schema": "hd2-branch-normalize-rekey/1",
        "mod": str(mod_dir),
        "backup": str(mod_dir.parent / (mod_dir.name + BACKUP_SUFFIX)),
        "targetArmorArchiveId": target,
        "targetArmorName": state.get("targetArmorName"),
        "directRekeyRemoved": len(removed),
        "removedFiles": removed,
        "wardrobeKeptAsIntent": True,
        "runtimeSwitchOwner": "PhysBoneRuntime.branchBindings / r27 sessions",
        "deployed": False,
        "gameTested": False,
    }
    if receipt is not None:
        receipt.parent.mkdir(parents=True, exist_ok=True)
        receipt.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("mod_dir", type=Path)
    parser.add_argument("--receipt", type=Path)
    args = parser.parse_args()
    print(json.dumps(normalize(args.mod_dir, args.receipt), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
