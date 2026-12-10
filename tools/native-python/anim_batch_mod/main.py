from __future__ import annotations

import sys
from pathlib import Path


if __package__ in (None, ""):
    repository_root = Path(__file__).resolve().parents[1]
    sys.path.insert(0, str(repository_root))

from anim_batch_mod.cli import main


if __name__ == "__main__":
    import multiprocessing
    multiprocessing.freeze_support()
    if len(sys.argv) > 1 and sys.argv[1] == "offline-blink":
        from anim_batch_mod.offline_blink import main as blink_main
        raise SystemExit(blink_main(sys.argv[2:]))
    if len(sys.argv) > 1 and sys.argv[1] == "native-project":
        from anim_batch_mod.native_skeleton import main as native_main
        raise SystemExit(native_main(sys.argv[2:]))
    if len(sys.argv) > 1 and sys.argv[1] == "attachment-runtime":
        from anim_batch_mod.attachment_skeleton import main as attachment_main
        raise SystemExit(attachment_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=='prepare-config':
        from anim_batch_mod.native_config import main as config_main
        raise SystemExit(config_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=='prepare-native-model':
        from anim_batch_mod.attachment_skeleton import model_main
        raise SystemExit(model_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=="independent-animation":
        from anim_batch_mod.independent_profile_workflow import main
        raise SystemExit(main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=="single-hd2-project":
        from anim_batch_mod.single_skeleton import main as single_main
        raise SystemExit(single_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=="upload-animation":
        from anim_batch_mod.upload_animation import main as upload_main
        raise SystemExit(upload_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=="repair-animation-skeleton":
        from anim_batch_mod.skeleton_version_repair import main as repair_main
        raise SystemExit(repair_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=="primary-skeleton":
        from anim_batch_mod.primary_skeleton import main as primary_main
        raise SystemExit(primary_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=="sync-r17":
        from anim_batch_mod.r17_delivery_sync import main as r17_sync_main
        raise SystemExit(r17_sync_main(sys.argv[2:]))
    if len(sys.argv)>1 and sys.argv[1]=="sync-r18":
        from anim_batch_mod.r18_config_sync import main as r18_sync_main
        raise SystemExit(r18_sync_main(sys.argv[2:]))
    raise SystemExit(main())
