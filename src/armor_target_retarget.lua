-- 分支迭代 0.1：目标发现驱动的单位/骨架重绑。
--
-- 设计边界（与角色库一致）：
--   1. 本模块不直接替换护甲：不 spawn_unit、不改 Mesh.visibility、不销毁 Unit。
--      护甲的可见性仍由 r27 物理运行时和宿主 manager 的既有链路负责。
--   2. 只有发现唯一目标、签名连续两次稳定后，才通过 context.bind_unit 更换
--      unit 与 skeleton 绑定；足够同 owner / 同 route 时保留现有装配记录。
--   3. 按玩家独立维护会话：本地玩家与队友都走同一条发现-稳定-重绑流程，
--      不把其他玩家的换甲逻辑短路掉。
-- Lua 5.1 / LuaJIT 2.1 兼容；不依赖未约定的引擎 API。
local M = { VERSION = '0.1.0-branch-target-retarget' }

local unpack = unpack or table.unpack

local function finite(v)
    return type(v) == 'number' and v == v and math.abs(v) < 1e12
end

local function clamp(v, lo, hi)
    if v < lo then return lo end
    if v > hi then return hi end
    return v
end

local function emit(self, row, critical)
    row.version = M.VERSION
    row.schema = 'hd2-armor-target-retarget-v1'
    row.time = self.now
    row.gameTested = false
    return self.logger(row, critical == true)
end

local function text_id(S, value)
    if value == nil then return nil end
    if type(value) == 'string' or type(value) == 'number' then return tostring(value) end
    if type(S.IdString64) == 'table' and type(S.IdString64.to_hex) == 'function' then
        local ok, hex = pcall(S.IdString64.to_hex, value)
        if ok and type(hex) == 'string' and #hex == 16 then return hex:lower() end
    end
    return nil
end

local function unit_token(S, unit)
    return text_id(S, unit) or ('@' .. tostring(unit))
end

local function resource(S, U, unit)
    if type(U.resource_name) ~= 'function' then return nil end
    local ok, value = pcall(function() return text_id(S, U.resource_name(unit)) end)
    return ok and value or nil
end

local function alive(U, unit)
    if type(U.alive) ~= 'function' then return false end
    local ok, value = pcall(U.alive, unit)
    return ok and value == true
end

local function node_count(S, U, unit)
    if type(U.num_scene_graph_items) ~= 'function' then return nil end
    local ok, n = pcall(U.num_scene_graph_items, unit)
    if ok and finite(n) and n >= 0 and n == math.floor(n) then return n end
    return nil
end

local function is_avatar(S, U, unit, minNodes)
    if not alive(U, unit) then return false end
    if type(U.has_animation_state_machine) ~= 'function' then return false end
    local ok, has = pcall(U.has_animation_state_machine, unit)
    if not ok or has ~= true then return false end
    local n = node_count(S, U, unit)
    return n ~= nil and n >= minNodes
end

-- 只取根/头锚点的世界位置；拿不到就不参与归属，绝不用“离谁都近”的兜底。
local function anchor_pose(S, U, unit, anchor, cfg)
    if type(U.has_node) ~= 'function' or type(U.node) ~= 'function' or type(U.world_position) ~= 'function' then
        return nil
    end
    local okHas, has = pcall(U.has_node, unit, anchor)
    if not okHas or has ~= true then return nil end
    local okNode, node = pcall(U.node, unit, anchor)
    if not okNode or not finite(node) or node < 1 then return nil end
    local okPos, p = pcall(function()
        local v = { S.Vector3.to_elements(U.world_position(unit, node)) }
        return { v[1], v[2], v[3] }
    end)
    if not okPos or type(p) ~= 'table' or #p < 3 then return nil end
    for i = 1, 3 do if not finite(p[i]) then return nil end end
    local q = nil
    if cfg.useRotation and type(U.world_rotation) == 'function' and type(S.Quaternion) == 'table'
        and type(S.Quaternion.to_elements) == 'function' then
        local okQ, elems = pcall(function() return { S.Quaternion.to_elements(U.world_rotation(unit, node)) } end)
        if okQ and #elems == 4 then
            local good = true
            for i = 1, 4 do if not finite(elems[i]) then good = false end end
            if good then q = elems end
        end
    end
    return { p = p, q = q }
end

local function pose_match(a, b, cfg)
    if not a or not b then return false end
    local sum = 0
    for i = 1, 3 do
        local d = a.p[i] - b.p[i]
        sum = sum + d * d
    end
    if sum > cfg.positionTolerance * cfg.positionTolerance then return false end
    if a.q and b.q then
        local dot = math.abs(a.q[1] * b.q[1] + a.q[2] * b.q[2] + a.q[3] * b.q[3] + a.q[4] * b.q[4])
        if dot < cfg.rotationDot then return false end
    end
    return true
end

local function scene(self, now)
    local S = self.S
    if type(self.context.world) ~= 'function' then return nil, 'world_api_missing' end
    local ok, world = pcall(self.context.world)
    if not ok or world == nil then return nil, 'world_unstable' end
    if type(S.World.num_levels) == 'function' then
        local good, levels = pcall(S.World.num_levels, world)
        if not good or not finite(levels) or levels < 1 then return nil, 'loading_or_title' end
    end
    if self.world ~= world then
        self.world = world
        self.since = now
        self.sessions = {}
        self.pending = {}
        self.lastSummary = nil
        emit(self, { event = 'world_changed', world = unit_token(self.S, world) }, true)
    end
    if now - self.since < (self.cfg.sceneStableSeconds or 0.5) then return nil, 'scene_warmup' end
    if type(self.context.in_mission) == 'function' then
        local good, inside = pcall(self.context.in_mission)
        if good and inside == false then return nil, 'outside_mission' end
    end
    return world, nil
end

-- 每趟扫描：所有玩家 + 候选原装 Unit；每个候选件只归给 Pose 唯一匹配的玩家。
local function discover(self, world)
    local S = self.S
    if type(S.World) ~= 'table' or type(S.World.units) ~= 'function' then return nil, 'units_api_missing' end
    local ok, units = pcall(S.World.units, world)
    if not ok or type(units) ~= 'table' then return nil, 'units_unreadable' end

    local cfg, S, U = self.cfg, self.S, self.U
    local avatars, avatarUnits = {}, {}
    for _, unit in ipairs(units) do
        if is_avatar(S, U, unit, cfg.minAvatarNodes) then
            if #avatars < cfg.maxAvatars then
                avatars[#avatars + 1] = {
                    unit = unit,
                    token = unit_token(S, unit),
                    resource = resource(S, U, unit),
                    pose = anchor_pose(S, U, unit, 'root', cfg),
                    headPose = anchor_pose(S, U, unit, 'head', cfg),
                }
            end
        end
    end
    if #avatars == 0 then return nil, 'no_avatar' end
    for _, avatar in ipairs(avatars) do avatarUnits[avatar.unit] = avatar end

    local gear = {}
    for _, unit in ipairs(units) do
        if not avatarUnits[unit] and alive(U, unit) then
            local rid = resource(S, U, unit)
            local allowed = not cfg.original_resources or cfg.original_resources[rid] == true
            local n = node_count(S, U, unit)
            if allowed and n and n >= cfg.minGearNodes and n <= cfg.maxGearNodes then
                local pose = anchor_pose(S, U, unit, 'root', cfg)
                local anchor = 'root'
                if not pose then pose = anchor_pose(S, U, unit, 'head', cfg); anchor = 'head' end
                if pose then
                    local owner, ownerDistance = nil, math.huge
                    for _, avatar in ipairs(avatars) do
                        local leader = anchor == 'head' and avatar.headPose or avatar.pose
                        if pose_match(pose, leader, cfg) then
                            local dx, dy, dz = pose.p[1] - leader.p[1], pose.p[2] - leader.p[2], pose.p[3] - leader.p[3]
                            local d = dx * dx + dy * dy + dz * dz
                            if d < ownerDistance then owner, ownerDistance = avatar, d end
                        end
                    end
                    -- 唯一归属：Pose 同时对上两个 avatar 就不算目标，宁可下拍再看。
                    if owner then
                        local matches = 0
                        for _, avatar in ipairs(avatars) do
                            local leader = anchor == 'head' and avatar.headPose or avatar.pose
                            if pose_match(pose, leader, cfg) then matches = matches + 1 end
                        end
                        if matches == 1 then
                            gear[#gear + 1] = { unit = unit, token = unit_token(S, unit), resource = rid,
                                anchor = anchor, nodes = n, owner = owner, distance = ownerDistance }
                        end
                    end
                end
            end
        end
    end
    local summary = #avatars .. '/' .. #gear
    if self.lastSummary ~= summary then
        self.lastSummary = summary
        emit(self, { event = 'discovery_summary', avatars = #avatars, gear = #gear,
            unitSwitch = 0, skeletonSwitch = 0 }, false)
    end
    return { avatars = avatars, gear = gear }, nil
end

local function signature(self, avatar, gear)
    local rows = {}
    for _, row in ipairs(gear) do
        rows[#rows + 1] = row.token .. ':' .. tostring(row.resource) .. ':' .. row.anchor .. ':' .. tostring(row.nodes)
    end
    table.sort(rows)
    local session = type(self.context.session_key) == 'function' and self.context.session_key() or nil
    local route = type(self.context.route_key) == 'function' and self.context.route_key(avatar.unit) or avatar.resource
    return table.concat({ avatar.token, tostring(avatar.resource), tostring(session), tostring(route),
        table.concat(rows, '|') }, ';')
end

local function bind(self, avatar, gear, sig, reason)
    if type(self.context.bind_unit) ~= 'function' then return false, 'bind_unit_missing' end
    local plan = {
        avatar = avatar.unit, avatarToken = avatar.token, unit = gear.unit, unitToken = gear.token,
        skeleton = avatar.unit, resource = gear.resource, anchor = gear.anchor, route = avatar.resource,
        signature = sig, reason = reason, ownerIsLocal = avatar.order == 1,
    }
    local ok, err = pcall(self.context.bind_unit, avatar.unit, plan)
    if not ok or err == false then
        local message = ok and tostring(err or 'bind_rejected') or tostring(err):sub(1, 240)
        emit(self, { event = 'unit_skeleton_bind_rejected', instance = avatar.token, signature = sig,
            reason = reason, error = message, unitSwitch = 0, skeletonSwitch = 0 }, true)
        return false, message
    end
    return true, nil
end

function M.new(S, cfg, logger, context)
    assert(type(S) == 'table', 'engine surface required')
    assert(type(cfg) == 'table', 'config required')
    assert(type(logger) == 'function', 'logger required')
    context = context or {}
    local defaults = {
        pollSeconds = 0.2,
        stablePolls = 2,
        sceneStableSeconds = 0.5,
        minAvatarNodes = 90,
        minGearNodes = 2,
        maxGearNodes = 256,
        maxAvatars = 4,
        positionTolerance = 0.02,
        rotationDot = 0.9999,
        useRotation = true,
        retrySeconds = 1.0,
        detachSeconds = 3.0,
    }
    for key, value in pairs(defaults) do if cfg[key] == nil then cfg[key] = value end end
    cfg.minGearNodes = clamp(cfg.minGearNodes, 1, 256)
    cfg.maxAvatars = clamp(cfg.maxAvatars, 1, 16)
    cfg.stablePolls = math.max(2, math.floor(cfg.stablePolls))

    local self = {
        S = S, U = S.Unit or {}, cfg = cfg, logger = logger, context = context,
        now = 0, world = nil, since = 0, sessions = {}, pending = {}, lastPoll = nil,
        binds = 0, rejects = 0,
    }

    emit(self, { event = 'loaded', pollSeconds = cfg.pollSeconds, stablePolls = cfg.stablePolls,
        policy = 'discover_then_bind_unit_and_skeleton', directArmorReplacement = false,
        perPlayerSessions = true, capabilities = {
            bind = type(context.bind_unit) == 'function',
            restore = type(context.restore_unit) == 'function',
        } }, true)

    function self:tick(phase, now)
        if not finite(now) then return end
        self.now = now
        if phase ~= 'render' then return end
        if not next(self.sessions) and not self.lastPoll and now < 0 then return end
        if self.lastPoll and now - self.lastPoll < cfg.pollSeconds then return end
        local world, why = scene(self, now)
        if not world then self.lastReason = why; return end
        self.lastPoll = now
        local scan, problem = discover(self, world)
        if not scan then
            emit(self, { event = 'discovery_wait', reason = problem }, false)
            return
        end

        local current = {}
        for index, avatar in ipairs(scan.avatars) do
            avatar.order = index
            local mine = {}
            for _, row in ipairs(scan.gear) do
                if row.owner.token == avatar.token then mine[#mine + 1] = row end
            end
            current[avatar.token] = { avatar = avatar, gear = mine, seen = now }
            if #mine == 0 then current[avatar.token].reason = 'no_unique_target' end
        end

        for token, session in pairs(self.sessions) do
            if not current[token] or now - session.lastSeen > cfg.detachSeconds then
                local restored = true
                if session.active and type(context.restore_unit) == 'function' then
                    local ok, err = pcall(context.restore_unit, session.avatar.unit, session.active)
                    restored = ok and err ~= false
                end
                self.sessions[token] = nil
                self.pending[token] = nil
                emit(self, { event = 'target_detached', instance = token, restored = restored }, true)
            end
        end

        for token, entry in pairs(current) do
            local avatar = entry.avatar
            if #entry.gear > 0 then
                local sig = signature(self, avatar, entry.gear)
                local session = self.sessions[token]
                if session and session.signature == sig then
                    session.lastSeen = now
                    session.active.route = avatar.resource
                    self.pending[token] = nil
                else
                    local pending = self.pending[token]
                    if not pending or pending.signature ~= sig then
                        pending = { signature = sig, count = 0, retryAt = 0 }
                        self.pending[token] = pending
                    end
                    if pending.count < cfg.stablePolls then pending.count = pending.count + 1 end
                    if pending.count >= cfg.stablePolls and now >= pending.retryAt then
                        local fast = session ~= nil and session.active ~= nil
                            and session.avatar.token == avatar.token
                            and session.avatar.resource == avatar.resource
                        local done, err = bind(self, avatar, entry.gear, sig, fast and 'same_owner_same_route' or 'target_discovered')
                        if done then
                            self.binds = self.binds + 1
                            self.sessions[token] = {
                                avatar = avatar, signature = sig, lastSeen = now, active = {
                                    avatar = avatar.unit, unit = entry.gear[1].unit, skeleton = avatar.unit,
                                    signature = sig, route = avatar.resource,
                                },
                            }
                            self.pending[token] = nil
                            emit(self, { event = fast and 'solo_armor_retargeted' or 'target_bound',
                                instance = token, ownerIsLocal = avatar.order == 1,
                                assemblyKept = fast, unitSwitch = 1, skeletonSwitch = 1,
                                directArmorReplacement = false, originals = #entry.gear }, true)
                        else
                            self.rejects = self.rejects + 1
                            pending.retryAt = now + cfg.retrySeconds
                            if session and session.active and type(context.restore_unit) == 'function' then
                                pcall(context.restore_unit, session.avatar.unit, session.active)
                            end
                        end
                    else
                        emit(self, { event = 'target_waiting_stable', instance = token,
                            polls = pending.count, required = cfg.stablePolls }, false)
                    end
                end
            else
                self.pending[token] = nil
                emit(self, { event = entry.reason or 'no_target', instance = token, unitSwitch = 0,
                    skeletonSwitch = 0 }, false)
            end
        end
    end

    function self:shutdown()
        local restored = 0
        for token, session in pairs(self.sessions) do
            if session.active and type(context.restore_unit) == 'function' then
                local ok = pcall(context.restore_unit, session.avatar.unit, session.active)
                if ok then restored = restored + 1 end
            end
            self.sessions[token] = nil
        end
        self.pending = {}
        emit(self, { event = 'shutdown', restored = restored, unitSwitch = 0, skeletonSwitch = 0 }, true)
    end

    function self:stats()
        return { binds = self.binds, rejects = self.rejects,
            sessions = (function() local n = 0; for _ in pairs(self.sessions) do n = n + 1 end; return n end)() }
    end

    return self
end

return M
