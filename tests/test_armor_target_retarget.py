"""Offline regression for the branch armor target/unit/skeleton retarget module.

Run with the Python 3.11 environment that has lupa installed:
  F:/TOOLS/python3.11/python.exe tests/test_armor_target_retarget.py
"""
from __future__ import annotations

import re
import unittest
from pathlib import Path

from lupa.lua51 import LuaRuntime as Lua51
from lupa.luajit21 import LuaRuntime as LuaJIT

ROOT = Path(__file__).resolve().parents[1]
STUB = (ROOT / "tests" / "engine_stub.lua").read_text(encoding="utf-8")
SOURCE = (ROOT / "src" / "armor_target_retarget.lua").read_text(encoding="utf-8")
WRAP_COUNTER = 0


def wrap(lua, fn):
    """Expose a Python callable as a real Lua function (lupa userdata is not one)."""
    global WRAP_COUNTER
    WRAP_COUNTER += 1
    lua.globals().PY_FNS[WRAP_COUNTER] = fn
    return lua.eval(f"function(...) return PY_FNS[{WRAP_COUNTER}](...) end")


def runtime(cls):
    lua = cls(encoding="utf-8")
    lua.globals().BRANCH = str(ROOT).replace("\\", "/")
    lua.globals().PY_FNS = lua.table()
    lua.globals().STUB = lua.execute(STUB)
    return lua


def make_module(lua, units, *, bind=None, restore=None, cfg=None):
    make_unit = lua.globals().STUB.unit
    lua_units = lua.table_from([
        make_unit(u[0], u[1], lua.table_from(u[2]), lua.table_from(u[3]))
        for u in units
    ])
    spec = lua.table(units=lua_units, world="loader-main-world")
    engine = lua.globals().STUB.build(spec)

    events, binds, restores = [], [], []

    def default_bind(avatar, plan):
        binds.append({"avatar": avatar, "unit": plan["unit"], "skeleton": plan["skeleton"],
                      "reason": plan["reason"], "assemblyKept": plan["ownerIsLocal"]})
        return True

    def default_restore(avatar, plan):
        restores.append({"avatar": avatar, "unit": plan["unit"]})
        return True

    ctx = lua.table()
    ctx.world = wrap(lua, lambda: "loader-main-world")
    ctx.session_key = wrap(lua, lambda: "session-1")
    ctx.bind_unit = wrap(lua, bind or default_bind)
    ctx.restore_unit = wrap(lua, restore or default_restore)

    def log_row(row, critical):
        events.append({"row": dict(row), "critical": bool(critical)})

    module = lua.execute(
        "local f = assert(loadfile(BRANCH .. '/src/armor_target_retarget.lua')); return f()"
    )
    cfg = cfg or lua.table()
    instance = module.new(engine, cfg, wrap(lua, log_row), ctx)
    return instance, events, binds, restores, lua_units


def avatar(uid, x=0.0, **kw):
    return (uid, "00000000000000a1", [x, 0.0, 0.0], kw)


def gear(uid, x=0.0, **kw):
    kw.setdefault("anim", False)
    kw.setdefault("nodes", 8)
    return (uid, "00000000000000b1", [x, 0.0, 0.0], kw)


class Regression(unittest.TestCase):
    def check_runtime(self, cls):
        lua = runtime(cls)
        units = [avatar("0000000000000001", 0.0), avatar("0000000000000002", 8.0),
                 gear("0000000000000003", 0.0), gear("0000000000000004", 8.0)]
        instance, events, binds, restores, _ = make_module(lua, units)
        for now in (0.0, 0.2, 0.6, 0.9, 1.2, 1.5):
            instance.tick(instance, "render", now)
        # Both the local player and the teammate get their own discovered target.
        self.assertEqual(len(binds), 2)
        self.assertEqual({b["reason"] for b in binds}, {"target_discovered"})
        rows = [e["row"] for e in events]
        self.assertTrue(any(r.get("event") == "target_bound" for r in rows))
        self.assertTrue(all(r.get("directArmorReplacement") is False for r in rows
                            if "directArmorReplacement" in r))
        instance.shutdown(instance)
        self.assertEqual(len(restores), 2)

    def test_lua51_two_player_independent_sessions(self):
        self.check_runtime(Lua51)

    def test_luajit_two_player_independent_sessions(self):
        self.check_runtime(LuaJIT)

    def test_two_stable_polls_required(self):
        lua = runtime(Lua51)
        units = [avatar("0000000000000001"), gear("0000000000000003")]
        instance, events, binds, _, _ = make_module(lua, units)
        instance.tick(instance, "render", 0.0)
        instance.tick(instance, "render", 0.6)
        self.assertEqual(len(binds), 0)
        waiting = [e["row"] for e in events if e["row"].get("event") == "target_waiting_stable"]
        self.assertTrue(waiting)
        instance.tick(instance, "render", 0.9)
        self.assertEqual(len(binds), 1)

    def test_same_owner_fast_path_keeps_assembly(self):
        lua = runtime(Lua51)
        units = [avatar("0000000000000001"), gear("0000000000000003")]
        instance, events, binds, _, lua_units = make_module(lua, units)
        instance.tick(instance, "render", 0.0)
        for now in (0.6, 0.9):
            instance.tick(instance, "render", now)
        self.assertEqual(len(binds), 1)

        # Same avatar, same route, new native armor Unit identity: the fast path
        # rebinds unit/skeleton but explicitly reports assemblyKept.
        lua_units[2].id = "0000000000000009"
        instance.tick(instance, "render", 1.2)
        instance.tick(instance, "render", 1.5)
        rows = [e["row"] for e in events]
        fast = [r for r in rows if r.get("event") == "solo_armor_retargeted"]
        self.assertTrue(fast)
        self.assertTrue(all(r.get("assemblyKept") is True for r in fast))
        self.assertTrue(all(r.get("unitSwitch") == 1 and r.get("skeletonSwitch") == 1 for r in fast))

    def test_ambiguous_owner_is_not_a_target(self):
        lua = runtime(Lua51)
        units = [avatar("0000000000000001", 0.0), avatar("0000000000000002", 0.0),
                 gear("0000000000000003", 0.0)]
        instance, events, binds, _, _ = make_module(lua, units)
        for now in (0.6, 0.9, 1.2):
            instance.tick(instance, "render", now)
        self.assertEqual(len(binds), 0)
        self.assertTrue(any(e["row"].get("event") == "no_unique_target" for e in events))

    def test_bind_failure_restores_and_retries(self):
        lua = runtime(Lua51)
        units = [avatar("0000000000000001"), gear("0000000000000003")]
        calls = []

        def flaky_bind(avatar, plan):
            calls.append(plan["signature"])
            return len(calls) > 1

        instance, events, binds, restores, _ = make_module(lua, units, bind=flaky_bind)
        instance.tick(instance, "render", 0.0)
        for now in (0.6, 0.9, 1.0):
            instance.tick(instance, "render", now)
        self.assertEqual(len(calls), 1)
        self.assertTrue(any(e["row"].get("event") == "unit_skeleton_bind_rejected" for e in events))
        instance.tick(instance, "render", 2.1)
        instance.tick(instance, "render", 2.4)
        self.assertEqual(len(calls), 2)

    def test_source_has_no_direct_armor_replacement(self):
        for pattern in (r"U\.spawn_unit\s*\(", r"S\.Mesh\.visibility\s*\(", r"U\.destroy_unit\s*\(",
                        r"set_model\s*\(", r"bodygroup\s*\("):
            self.assertIsNone(re.search(pattern, SOURCE, re.IGNORECASE), pattern)


if __name__ == "__main__":
    unittest.main(verbosity=2)
