-- Minimal Stingray surface used by the offline retarget regression tests.
-- It deliberately exposes no mesh-visibility or spawn API: the module under
-- test must not need them.
local M = {}

function M.build(spec)
    local units = spec.units
    local S = {
        Unit = {}, World = {}, Application = {}, IdString64 = {},
        Vector3 = {}, Quaternion = {}, Matrix4x4 = {},
    }
    function S.IdString64.to_hex(value)
        if type(value) == 'string' then return value end
        return value and value.id or nil
    end
    function S.Vector3.to_elements(v) return v[1], v[2], v[3] end
    function S.Quaternion.to_elements(q) return q[1], q[2], q[3], q[4] end
    function S.Matrix4x4.to_elements(m) return unpack(m) end
    function S.Application.main_world() return spec.world end
    function S.World.num_levels() return 3 end
    function S.World.units() local out = {}; for _, u in ipairs(units) do out[#out + 1] = u end; return out end
    function S.Unit.alive(u) return u.alive ~= false end
    function S.Unit.resource_name(u) return u.resource end
    function S.Unit.has_animation_state_machine(u) return u.anim == true end
    function S.Unit.num_scene_graph_items(u) return u.nodes or 0 end
    function S.Unit.has_node(u, name) return u.nodesByAnchor[name] ~= nil end
    function S.Unit.node(u, name) return u.nodesByAnchor[name] end
    function S.Unit.world_position(u, index) return u.poses[index].p end
    function S.Unit.world_rotation(u, index) return u.poses[index].q end
    return S
end

function M.unit(id, resource, position, opts)
    opts = opts or {}
    local u = {
        id = id, resource = resource, anim = opts.anim ~= false, nodes = opts.nodes or 120,
        alive = true, nodesByAnchor = {}, poses = {},
    }
    local function add(anchor, p, q)
        u.nodesByAnchor[anchor] = #u.poses + 1
        u.poses[#u.poses + 1] = { p = p or position, q = q or { 0, 0, 0, 1 } }
    end
    add('root', position, opts.q)
    if opts.head ~= false then add('head', position, opts.q) end
    return u
end

return M
