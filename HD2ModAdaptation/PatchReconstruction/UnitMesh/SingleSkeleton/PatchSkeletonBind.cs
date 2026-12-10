using System.Numerics;

namespace HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;

/// <summary>A shared HD2 bind derived from the actual Patch model, not another model's calibration.</summary>
public sealed record PatchSkeletonBind(UnitTransformInfo Transforms, IReadOnlySet<uint> BodyHashes)
{
    public const string Policy = "hd2-source-sized-shared-bind-v1";
    public const string HelmetAlignmentPolicy = "helmet-armor-world-positions-native-fingers-r2";
    // Optional mode: uniform whole-rig scale from the native root, children inherit through FK,
    // then a vertical offset restores the pre-scale ground contact. Independent of the source-facing
    // alignment above so the default behaviour (and its tests) stay byte-for-byte unchanged.
    public const string UniformRootScalePolicy = "hd2-uniform-root-scale-grounded-v1";

    private static readonly HashSet<string> BodyNames = new(StringComparer.Ordinal)
    {
        "boss", "hips", "spine1", "spine2", "chest", "neck", "head",
        "l_clavicle", "r_clavicle", "l_shoulder", "r_shoulder", "l_elbow", "r_elbow",
        "l_hand", "r_hand", "l_hand_twist", "r_hand_twist", "l_shoulder_twist", "r_shoulder_twist",
        "l_thigh", "r_thigh", "l_knee", "r_knee", "l_foot", "r_foot", "l_ball", "r_ball", "l_toe", "r_toe",
    };

    public static PatchSkeletonBind Create(UnitTransformInfo reference, UnitBoneNames names, UnitTransformInfo source, double modelScale)
        => Create(reference, names, source, modelScale, false);

    public static PatchSkeletonBind Create(UnitTransformInfo reference, UnitBoneNames names,
        UnitTransformInfo source, double modelScale, bool alignSourceWorldPositions)
    {
        if (!double.IsFinite(modelScale) || modelScale <= 0 || modelScale > 10)
            throw new ArgumentOutOfRangeException(nameof(modelScale), "模型大小倍率必须大于 0 且不超过 10。");
        var refWorld = WorldTransforms(reference);
        var sourceWorld = WorldTransforms(source);
        var sourceByHash = Index(source.NameHashes);
        var nameByHash = names.Hashes.Zip(names.Names).ToDictionary(x => x.First, x => x.Second);
        var body = reference.NameHashes.Where(h => nameByHash.TryGetValue(h, out var name)
            && (BodyNames.Contains(name) || name.Contains("_finger", StringComparison.Ordinal))).ToHashSet();
        foreach (var required in new[] { "boss", "hips", "chest", "head", "l_shoulder", "r_shoulder", "l_elbow", "r_elbow", "l_hand", "r_hand", "l_thigh", "r_thigh", "l_knee", "r_knee", "l_foot", "r_foot" })
        {
            var hash = nameByHash.SingleOrDefault(x => x.Value == required).Key;
            if (hash == 0 || !sourceByHash.ContainsKey(hash))
                throw new InvalidDataException($"Patch 模型缺少 HD2 身体骨 {required}，不能制作单骨架动画。");
        }
        if (alignSourceWorldPositions) return AlignWorldPositions(reference, source, body, nameByHash, (float)modelScale);
        var scale = (float)modelScale;
        var locals = reference.LocalTransforms.ToArray();
        for (var i = 0; i < locals.Length; i++)
        {
            var hash = reference.NameHashes[i];
            // Keep every native control marker/volume local and scale exactly. They are not body lengths.
            if (!body.Contains(hash) || !sourceByHash.TryGetValue(hash, out var s)) continue;
            var parent = Parent(reference, i);
            var position = Vector(locals[i].Position);
            if (nameByHash[hash] == "boss")
            {
                // The source's pelvis height is an authoring choice, not the bundled avatar's height.
                var desired = sourceWorld[s].Translation * scale;
                position = parent < 0 ? desired : Vector3.Transform(desired, Inverse(refWorld[parent]));
            }
            else if (parent >= 0 && sourceByHash.TryGetValue(reference.NameHashes[parent], out var sp))
            {
                var sourceLocal = sourceWorld[s] * Inverse(sourceWorld[sp]);
                var length = sourceLocal.Translation.Length() * scale;
                // Some native roots intentionally coincide. Do not divide by zero or discard a real source offset.
                position = position.Length() > 1e-7f ? Vector3.Normalize(position) * length : sourceLocal.Translation * scale;
            }
            else position *= scale;
            locals[i] = locals[i] with { Position = Values(position) };
        }
        var transformed = reference with { LocalTransforms = locals };
        var worlds = WorldTransforms(transformed);
        transformed = transformed with { Matrices = worlds.Select(m => new UnitTransformMatrix(Values(m))).ToArray() };
        return new(transformed, body);
    }

    /// <summary>
    /// Optional scale mode: scale the whole rig uniformly from its root bones; every child inherits
    /// that scale through the FK chain; then shift vertically so ground contact (the lowest body-bone
    /// world Z) is exactly what it was before scaling. Body bones are first aligned to the source at
    /// scale 1 so the source's proportions are kept; unlike the source-sized mode, <b>all</b> bones —
    /// including control/helper/attachment bones — then scale by the same factor, so no part is left
    /// at native size. The default <see cref="Create"/> path is untouched.
    /// </summary>
    public static PatchSkeletonBind CreateUniformRootScaled(UnitTransformInfo reference, UnitBoneNames names,
        UnitTransformInfo source, double modelScale)
    {
        if (!double.IsFinite(modelScale) || modelScale <= 0 || modelScale > 10)
            throw new ArgumentOutOfRangeException(nameof(modelScale), "模型大小倍率必须大于 0 且不超过 10。");
        var s = (float)modelScale;
        var nameByHash = names.Hashes.Zip(names.Names).ToDictionary(x => x.First, x => x.Second);
        var body = reference.NameHashes.Where(h => nameByHash.TryGetValue(h, out var name)
            && (BodyNames.Contains(name) || name.Contains("_finger", StringComparison.Ordinal))).ToHashSet();
        var sourceByHash = Index(source.NameHashes);
        foreach (var required in new[] { "boss", "hips", "chest", "head", "l_shoulder", "r_shoulder", "l_elbow", "r_elbow",
            "l_hand", "r_hand", "l_thigh", "r_thigh", "l_knee", "r_knee", "l_foot", "r_foot" })
        {
            var hash = nameByHash.SingleOrDefault(x => x.Value == required).Key;
            if (hash == 0 || !sourceByHash.ContainsKey(hash))
                throw new InvalidDataException($"Patch 模型缺少 HD2 身体骨 {required}，不能制作单骨架动画。");
        }

        // (1) Align body bones to the source at scale 1: keep the source's exact proportions.
        var baseBind = AlignWorldPositions(reference, source, body, nameByHash, 1f);
        var baseInfo = baseBind.Transforms;
        var baseWorld = WorldTransforms(baseInfo);
        var groundBefore = LowestBodyZ(baseInfo, baseWorld, body);

        // (2) Uniform scale from every root. A root has no parent, so its world matrix IS its local
        //     matrix; scaling the root's local position AND local scale by s multiplies every
        //     descendant's world matrix by diag(s,s,s,1) through FK. All bones — body, control,
        //     helper and attachment — therefore scale by exactly s, which is what "children
        //     inherit the root scale" means and what the old body-only path could not guarantee.
        var roots = Enumerable.Range(0, baseInfo.NameHashes.Count).Where(i => Parent(baseInfo, i) < 0).ToArray();
        if (roots.Length == 0) throw new InvalidDataException("Patch 骨架没有根骨，无法按根骨等比缩放。");
        var locals = baseInfo.LocalTransforms.ToArray();
        foreach (var i in roots)
        {
            var position = Vector(locals[i].Position) * s;
            var scale = Vector(locals[i].Scale) * s;
            locals[i] = locals[i] with { Position = Values(position), Scale = Values(scale) };
        }

        // (3) Ground compensation. After the uniform scale the lowest body Z is groundBefore*s.
        //     Add dz to each root's local Z (a world-space translation for a parentless root) so the
        //     whole rig shifts back and the feet touch the ground exactly where they did before.
        var dz = groundBefore * (1f - s);
        foreach (var i in roots)
        {
            var position = Vector(locals[i].Position);
            locals[i] = locals[i] with { Position = Values(new Vector3(position.X, position.Y, position.Z + dz)) };
        }
        var scaled = baseInfo with { LocalTransforms = locals };
        var scaledWorld = WorldTransforms(scaled);
        var groundAfter = LowestBodyZ(scaled, scaledWorld, body);
        if (MathF.Abs(groundAfter - groundBefore) > 2e-4f)
            throw new InvalidDataException("等比缩放后接地高度未能还原到缩放前。");
        var transformed = scaled with
        {
            Matrices = scaledWorld.Select(w => new UnitTransformMatrix(Values(w))).ToArray()
        };
        return new(transformed, body);
    }

    private static float LowestBodyZ(UnitTransformInfo info, Matrix4x4[] worlds, IReadOnlySet<uint> body)
    {
        var lowest = float.PositiveInfinity;
        for (var i = 0; i < info.NameHashes.Count; i++)
            if (body.Contains(info.NameHashes[i]))
                lowest = MathF.Min(lowest, worlds[i].Translation.Z);
        return lowest;
    }

    /// <summary>Use Helmet_Armor world bone positions, not template directions or another part's segment lengths.</summary>
    private static PatchSkeletonBind AlignWorldPositions(UnitTransformInfo reference, UnitTransformInfo source,
        IReadOnlySet<uint> body, IReadOnlyDictionary<uint, string> names, float scale)
    {
        var sourceWorld = WorldTransforms(source); var sourceIndex = Index(source.NameHashes);
        var aligned = body.ToHashSet();
        foreach (var pair in names.Where(pair => pair.Value == "root")) aligned.Add(pair.Key);
        var locals = reference.LocalTransforms.ToArray();
        var worlds = new Matrix4x4[locals.Length]; var done = new bool[locals.Length];
        Matrix4x4 Visit(int i)
        {
            if (done[i]) return worlds[i];
            var parent = Parent(reference, i); var parentWorld = parent < 0 ? Matrix4x4.Identity : Visit(parent);
            if (aligned.Contains(reference.NameHashes[i]) && sourceIndex.TryGetValue(reference.NameHashes[i], out var original))
            {
                var desired = sourceWorld[original].Translation * scale;
                var localPosition = parent < 0 ? desired : Vector3.Transform(desired, Inverse(parentWorld));
                var local = locals[i];
                if (names.TryGetValue(reference.NameHashes[i], out var segmentName) && IsPhalanxSegment(segmentName))
                {
                    var expectedParent = segmentName[..^1] + (segmentName[^1] == '2' ? "1" : "2");
                    if (parent < 0 || !names.TryGetValue(reference.NameHashes[parent], out var parentName)
                        || parentName != expectedParent || !sourceIndex.TryGetValue(reference.NameHashes[parent], out var sourceParent))
                        throw new InvalidDataException($"Helmet_Armor 指节父链缺失：{segmentName}。");
                    var originalAxis = Vector(reference.LocalTransforms[i].Position);
                    if (originalAxis.Length() < 1e-8f) throw new InvalidDataException($"原生指节轴长度为零：{segmentName}。");
                    var axis = Vector3.Normalize(originalAxis);
                    var inheritedScale = Vector3.TransformNormal(axis, parentWorld).Length();
                    var desiredLength = Vector3.Distance(sourceWorld[original].Translation, sourceWorld[sourceParent].Translation) * scale;
                    if (inheritedScale < 1e-8f || desiredLength < 1e-8f)
                        throw new InvalidDataException($"Helmet_Armor 指节长度/父缩放无效：{segmentName}。");
                    // MCP placement follows Helmet_Armor; the two phalanges keep native local directions,
                    // native rotations, and their own source world lengths. Do not bypass the Python axis gate.
                    localPosition = axis * (desiredLength / inheritedScale);
                }
                if (names.TryGetValue(reference.NameHashes[i], out var boneName) && !boneName.Contains("_finger", StringComparison.Ordinal))
                {
                    // Follow Helmet_Armor body frames as well as its positions. Native finger/control locals stay protected.
                    var frame = sourceWorld[original] * Inverse(parentWorld);
                    if (!Matrix4x4.Decompose(frame, out _, out var rotation, out _))
                        throw new InvalidDataException("Helmet_Armor 身体骨矩阵无法分解。");
                    var r = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
                    local = local with { Rotation = new float[] { r.M11,r.M12,r.M13,r.M21,r.M22,r.M23,r.M31,r.M32,r.M33 } };
                }
                locals[i] = local with { Position = Values(localPosition) };
            }
            worlds[i] = Local(locals[i]) * parentWorld; done[i] = true;
            return worlds[i];
        }
        for (var i = 0; i < locals.Length; i++) Visit(i);
        foreach (var hash in aligned.Where(sourceIndex.ContainsKey))
        {
            var i = Array.IndexOf(reference.NameHashes.ToArray(), hash);
            var actual = worlds[i].Translation;
            if (names.TryGetValue(hash, out var segmentName) && IsPhalanxSegment(segmentName))
            {
                var parent = Parent(reference, i);
                var sourceParent = sourceIndex[reference.NameHashes[parent]];
                var sourceLength = Vector3.Distance(sourceWorld[sourceIndex[hash]].Translation, sourceWorld[sourceParent].Translation) * scale;
                if (MathF.Abs(Vector3.Distance(actual, worlds[parent].Translation) - sourceLength) > 2e-5f
                    || Vector3.Dot(Vector3.Normalize(Vector(locals[i].Position)), Vector3.Normalize(Vector(reference.LocalTransforms[i].Position))) < 1-1e-6f)
                    throw new InvalidDataException($"Helmet_Armor 原生指轴/来源长度校验失败：{segmentName}。");
                continue;
            }
            if (Vector3.Distance(actual, sourceWorld[sourceIndex[hash]].Translation * scale) > 2e-5f)
                throw new InvalidDataException($"Helmet_Armor 骨位置对齐失败：{hash:x8}。");
        }
        var transforms = reference with { LocalTransforms = locals,
            Matrices = worlds.Select(world => new UnitTransformMatrix(Values(world))).ToArray() };
        return new(transforms, body);
    }

    private static bool IsPhalanxSegment(string name) => name.Contains("_finger", StringComparison.Ordinal)
        && (name.EndsWith("2", StringComparison.Ordinal) || name.EndsWith("3", StringComparison.Ordinal));

    /// <summary>
    /// Preserve every source node index: opaque native LOD/culling records also reference this table.
    /// Replace shared frames/parents by hash and append only missing native nodes after the source graph.
    /// </summary>
    public UnitTransformInfo ForUnit(UnitTransformInfo source)
    {
        _ = WorldTransforms(source);
        _ = WorldTransforms(Transforms);
        var shared = Index(Transforms.NameHashes);
        var originals = Index(source.NameHashes);
        var missing = Transforms.NameHashes.Where(hash => !originals.ContainsKey(hash)).ToArray();
        var hashes = source.NameHashes.Concat(missing).ToArray();
        if (hashes.Length > ushort.MaxValue)
            throw new InvalidDataException("Patch source-preserving graph exceeds the uint16 node-index limit (0xffff is a root sentinel).");
        var targetByHash = Index(hashes);
        var locals = new UnitLocalTransform[hashes.Length];
        var entries = new UnitTransformEntry[hashes.Length];
        for (var i = 0; i < hashes.Length; i++)
        {
            UnitTransformInfo owner;
            int index;
            if (shared.TryGetValue(hashes[i], out index)) owner = Transforms;
            else { owner = source; index = originals[hashes[i]]; }
            locals[i] = owner.LocalTransforms[index];
            var parent = Parent(owner, index);
            var parentIndex = parent < 0 ? i : targetByHash[owner.NameHashes[parent]];
            // Native dense entry encoding is 0,1,1,...; Increment is not the node ordinal
            // or a property of the bone/root hash. ParentIndex remains an absolute node index.
            entries[i] = new UnitTransformEntry(i == 0 ? (ushort)0 : (ushort)1, checked((ushort)parentIndex));
        }
        var result = new UnitTransformInfo(source.Reserved0, source.Reserved1, source.Reserved2,
            locals, [], entries, hashes);
        return result with { Matrices = WorldTransforms(result).Select(m => new UnitTransformMatrix(Values(m))).ToArray() };
    }

    public void ValidateSharedSource(UnitTransformInfo referenceSource, UnitTransformInfo candidate)
    {
        var a = WorldTransforms(referenceSource); var b = WorldTransforms(candidate);
        var ai = Index(referenceSource.NameHashes); var bi = Index(candidate.NameHashes);
        foreach (var hash in BodyHashes.Where(h => ai.ContainsKey(h) && bi.ContainsKey(h)))
        {
            var first = a[ai[hash]]; var second = b[bi[hash]];
            if (Vector3.Distance(first.Translation, second.Translation) > 2e-4f
                || RotationDifference(first, second) > 1e-6f)
                throw new InvalidDataException($"ZIP 中存在不同的身体 bind（{hash:x8}）。请将不同模型分开导入，不共用一份动画配置。");
        }
    }

    /// <summary>Animator Units can have no mesh tables; read their complete TransformInfo without a mesh parser.</summary>
    public static UnitTransformInfo ReadTransformInfo(byte[] toc)
    {
        if (toc.Length < 56) throw new InvalidDataException("参考 Unit TOC 过短。");
        var offset = BitConverter.ToUInt32(toc,52);
        if (offset == 0 || (ulong)offset+16 > (ulong)toc.Length) throw new InvalidDataException("参考 Unit 缺少 TransformInfo。");
        var count=BitConverter.ToUInt32(toc,(int)offset);
        if(count==0 || count>ushort.MaxValue || (ulong)offset+16+count*136UL>(ulong)toc.Length)
            throw new InvalidDataException("参考 Unit TransformInfo 数量/范围无效。");
        var info=UnitMeshReader.ReadTransformInfoFromUnitToc(toc);_=WorldTransforms(info);return info;
    }

    public static Matrix4x4[] WorldTransforms(UnitTransformInfo info)
    {
        var count = info.NameHashes.Count;
        if (count == 0 || info.LocalTransforms.Count != count || info.Entries.Count != count)
            throw new InvalidDataException("Patch TransformInfo 表不完整。");
        _ = Index(info.NameHashes);
        var worlds = new Matrix4x4[count]; var states = new byte[count];
        Matrix4x4 Visit(int i)
        {
            if (states[i] == 2) return worlds[i];
            if (states[i] == 1) throw new InvalidDataException("Patch 骨架存在循环父链。");
            states[i] = 1; var local = Local(info.LocalTransforms[i]); var parent = Parent(info, i);
            worlds[i] = parent < 0 ? local : local * Visit(parent);
            _ = Inverse(worlds[i]); states[i] = 2; return worlds[i];
        }
        for (var i = 0; i < count; i++) Visit(i);
        return worlds;
    }

    public static Matrix4x4 Local(UnitLocalTransform t)
    {
        if (t.Rotation.Count != 9 || t.Position.Count != 3 || t.Scale.Count != 3
            || t.Rotation.Concat(t.Position).Concat(t.Scale).Any(v => !float.IsFinite(v))
            || t.Scale.Any(v => v <= 0)) throw new InvalidDataException("Patch 骨架有非有限或奇异的局部变换。");
        var r = t.Rotation; var p = t.Position; var s = t.Scale;
        return new(r[0]*s[0],r[1]*s[0],r[2]*s[0],0,r[3]*s[1],r[4]*s[1],r[5]*s[1],0,
            r[6]*s[2],r[7]*s[2],r[8]*s[2],0,p[0],p[1],p[2],1);
    }

    public static Matrix4x4 Matrix(IReadOnlyList<float> v)
    {
        if (v.Count != 16 || v.Any(x => !float.IsFinite(x))) throw new InvalidDataException("Patch 有无效的 4×4 bind 矩阵。");
        return new(v[0],v[1],v[2],v[3],v[4],v[5],v[6],v[7],v[8],v[9],v[10],v[11],v[12],v[13],v[14],v[15]);
    }
    public static Matrix4x4 Inverse(Matrix4x4 m) => Matrix4x4.Invert(m, out var inverse)
        && Values(inverse).All(float.IsFinite) ? inverse : throw new InvalidDataException("Patch bind 矩阵不可逆。");
    public static float[] Values(Matrix4x4 m) => [m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44];
    public static float[] Values(Vector3 v) => [v.X,v.Y,v.Z];
    public static Vector3 Vector(IReadOnlyList<float> v) => new(v[0],v[1],v[2]);
    public static Dictionary<uint,int> Index(IReadOnlyList<uint> hashes)
    {
        if (hashes.Distinct().Count() != hashes.Count) throw new InvalidDataException("Patch 骨架节点 hash 重复。");
        return hashes.Select((h,i) => (h,i)).ToDictionary(x => x.h,x => x.i);
    }
    private static int Parent(UnitTransformInfo info, int i)
    {
        var p = info.Entries[i].ParentIndex;
        return p == i || p == ushort.MaxValue ? -1 : p < info.NameHashes.Count ? p
            : throw new InvalidDataException("Patch 骨架父节点越界。");
    }
    private static float RotationDifference(Matrix4x4 a, Matrix4x4 b)
    {
        if (!Matrix4x4.Decompose(a, out _, out var ar, out _) || !Matrix4x4.Decompose(b, out _, out var br, out _))
            throw new InvalidDataException("Patch 身体骨矩阵含剪切。");
        return 1 - MathF.Abs(Quaternion.Dot(ar, br));
    }
}
