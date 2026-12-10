"""B2 适配器离线回归：目标发现稳定后是否真的重绑 owner 的 unit/骨架会话。

验证点：
  1. 只释放目标玩家自己的 r27 会话，其他玩家会话保持不动；
  2. 释放后触发 fillPending，让 tryAttach 用新发现的 unit + avatar 骨架重挂；
  3. 不调用任何护甲 patch / 可见性 / spawn 写入；
  4. 离线未安装运行时时只登记意图，不伪造引擎写入。
"""
from __future__ import annotations

import importlib.util
import unittest
from pathlib import Path

from lupa.lua51 import LuaRuntime as Lua51
from lupa.luajit21 import LuaRuntime as LuaJIT

ROOT = Path(__file__).resolve().parents[1]
STUB = (ROOT / "tests" / "engine_stub.lua").read_text(encoding="utf-8")
MODULE = (ROOT / "src" / "armor_target_retarget.lua").read_text(encoding="utf-8")
WRAP_COUNTER = 0


def wrap(lua, fn):
    """Expose a Python callable as a real Lua function (lupa userdata is not one)."""
    global WRAP_COUNTER
    WRAP_COUNTER += 1
    lua.globals().PY_FNS[WRAP_COUNTER] = fn
    return lua.eval(f"function(...) return PY_FNS[{WRAP_COUNTER}](...) end")

_spec = importlib.util.spec_from_file_location("branch_build", ROOT / "tools" / "build_branch_patch.py")
build = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(build)
ADAPTER = build.ADAPTER.replace("__RETARGET_MODULE__", MODULE.rstrip())


def table_count(lua, table):
    return int(lua.eval("function(t) local n=0 for _ in pairs(t) do n=n+1 end return n end")(table))


def runtime(cls):
    lua = cls(encoding="utf-8")
    lua.globals().PY_FNS = lua.table()
    lua.globals().STUB = lua.execute(STUB)
    return lua


def make_case(lua, with_runtime=True):
    stub = lua.globals().STUB
    avatar1 = stub.unit("0000000000000001", "avatar-1", lua.table_from([0.0, 0.0, 0.0]), lua.table(anim=True, nodes=120))
    gear1 = stub.unit("0000000000000003", "gear-1", lua.table_from([0.0, 0.0, 0.0]), lua.table(anim=False, nodes=8))
    avatar2 = stub.unit("0000000000000002", "avatar-2", lua.table_from([10.0, 0.0, 0.0]), lua.table(anim=True, nodes=120))
    gear2 = stub.unit("0000000000000004", "gear-2", lua.table_from([20.0, 0.0, 0.0]), lua.table(anim=False, nodes=8))
    engine = stub.build(lua.table(
        units=lua.table_from([avatar1, gear1, avatar2, gear2]), world="loader-main-world"))

    released, logs = [], []
    session1 = lua.table(owner=avatar1, unit=gear1, tag="own-armor")
    session2 = lua.table(owner=avatar2, unit=gear2, tag="teammate-armor")
    state = lua.table(sessions=lua.table_from([session1, session2]), fillPending=False)
    state.logger = wrap(lua, lambda fmt, *args: logs.append(
        str(fmt) % tuple(str(a) for a in args) if args else str(fmt)))
    lua.globals().PhysBoneCompat = lua.table(release=wrap(
        lua, lambda session: released.append(session.tag)))
    lua.globals().PhysBoneRuntime = lua.table(install=wrap(
        lua, lambda stingray, options: state if with_runtime else None))
    if with_runtime:
        lua.globals().__hd2physbone_runtime = state
    else:
        lua.globals().__hd2physbone_runtime = None

    lua.execute(ADAPTER)
    events = []
    phys = lua.globals().PhysBoneRuntime
    phys.install(engine, lua.table())
    def log_row(row, critical):
        events.append((str(row["event"]), dict(row)))
    instance = phys.branchAdapter.new(engine, lua.table(), wrap(lua, log_row))
    return phys, instance, state, released, logs, events


class BranchAdapterBindTests(unittest.TestCase):
    def _assert_runtime_bind(self, cls):
        lua = runtime(cls)
        phys, instance, state, released, logs, _events = make_case(lua)
        for frame in (0, 36, 72):  # 场景稳定 + 两次签名稳定
            phys.branchAdapter.tick(instance, frame)
        self.assertEqual(released, ["own-armor"])
        self.assertEqual(len(state.sessions), 1)
        self.assertEqual(state.sessions[1].tag, "teammate-armor")
        self.assertTrue(state.fillPending)
        self.assertEqual(table_count(lua, phys.branchBindings), 1)
        bound = [row for name, row in _events if name == "target_bound"]
        self.assertEqual(len(bound), 1)
        self.assertFalse(bound[0]["directArmorReplacement"])

    def test_lua51_rebinds_only_target_owner(self):
        self._assert_runtime_bind(Lua51)

    def test_luajit_rebinds_only_target_owner(self):
        self._assert_runtime_bind(LuaJIT)

    def test_offline_without_runtime_only_records_intent(self):
        lua = runtime(Lua51)
        phys, instance, state, released, logs, _events = make_case(lua, with_runtime=False)
        for frame in (0, 36, 72):
            phys.branchAdapter.tick(instance, frame)
        self.assertEqual(released, [])
        self.assertEqual(len(state.sessions), 2)
        self.assertEqual(table_count(lua, phys.branchBindings), 1)

    def test_adapter_installed_before_auto_install(self):
        code = (ROOT / "outputs" / "branch-r27-b2-20261201" / "source" / "physical-r27-with-retarget.lua")
        if not code.is_file():
            self.skipTest("B2 包尚未构建")
        text = code.read_text(encoding="utf-8")
        self.assertLess(text.index("-- === HD2ModManager_branch target-discovery retarget (dev candidate B2) ==="),
                        text.index("-- ==== 自动安装 ===="))


if __name__ == "__main__":
    unittest.main(verbosity=2)
