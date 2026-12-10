using System.Numerics;
using HD2ModAdaptation.PatchReconstruction.UnitMesh.Canonical;

namespace HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;

public sealed record PatchSkeletonUnitConversion(PatchUnitMeshEditResult Edit, UnitMeshModel Model,
    long VertexCount, float MaximumVertexDisplacement, IReadOnlyList<int> RecoveredSkinningLods);

/// <summary>Pose Patch geometry and its inverse joints together; preserve UVs, materials, weights and every extra bone.</summary>
public static class PatchSkeletonMeshConverter
{
    public static PatchSkeletonUnitConversion Convert(PatchUnitMesh source, PatchSkeletonBind bind, CancellationToken token = default,
        UnitCustomizationInfo? customization = null)
    {
        if (source.CompositePayload is not null)
            throw new InvalidDataException("此 Patch Unit 使用外置 Composite 网格，当前骨架转换不支持；来源未修改。");
        var (model,recoveredLods) = RecoverExactCloneSkinning(ReadIndexGeometry(source));
        var transforms = bind.ForUnit(model.TransformInfo);
        if (!transforms.NameHashes.Take(model.TransformInfo.NameHashes.Count).SequenceEqual(model.TransformInfo.NameHashes))
            throw new InvalidDataException("Patch source node indices changed; opaque native LOD/culling references cannot be safely retained.");
        var targetIndices = PatchSkeletonBind.Index(transforms.NameHashes);
        uint Remap(uint old) => old < model.TransformInfo.NameHashes.Count
            ? checked((uint)targetIndices[model.TransformInfo.NameHashes[(int)old]])
            : throw new InvalidDataException("Patch BoneInfo 或网格 transform 索引越界。");
        var meshes = model.Meshes.Select(m => m with { TransformIndex = Remap(m.TransformIndex) }).ToArray();
        var target = model with { TransformInfo = transforms, TransformNameHashes = transforms.NameHashes, Meshes = meshes };
        var bones = new UnitBoneInfo[model.BoneInfos.Count];
        var deltas = new Dictionary<int,Matrix4x4[]>();
        for (var i = 0; i < bones.Length; i++)
        {
            var original = model.BoneInfos[i];
            var usingMeshes = meshes.Where(m => m.LodIndex == i).ToArray();
            if (usingMeshes.Length == 0) { bones[i] = original with { RealIndices = original.RealIndices.Select(Remap).ToArray() }; continue; }
            if (usingMeshes.Select(m => m.TransformIndex).Distinct().Count() != 1)
                throw new InvalidDataException("同一 LOD BoneInfo 有多个不同 mesh origin，拒绝错误地共用 inverse bind。");
            var indices = original.RealIndices.Select(Remap).ToArray();
            var issues = new List<CanonicalPlanDiagnostic>();
            var joints = CanonicalInverseJointMatrixCompiler.Build(target, usingMeshes[0].TransformIndex,
                indices.Select(x => checked((int)x)).ToArray(), issues);
            if (issues.Count != 0 || joints.Count != original.RealIndices.Count || original.BoneMatrices.Count != joints.Count)
                throw new InvalidDataException("Patch inverse bind 无法重建：" + string.Join("；", issues.Select(x => x.Message)));
            bones[i] = original with { RealIndices = indices, BoneMatrices = joints };
            deltas[i] = original.BoneMatrices.Zip(joints).Select(pair =>
                ReadMatrix(pair.First) * PatchSkeletonBind.Inverse(ReadMatrix(pair.Second))).ToArray();
        }
        target = target with { BoneInfos = bones };
        var posed = new List<UnitRawMeshData>(); long vertices = 0; var maxDisplacement = 0f;
        foreach (var raw in model.RawMeshData)
        {
            token.ThrowIfCancellationRequested();
            var mesh = model.Meshes.Single(m => m.Index == raw.MeshInfoIndex);
            var stream = model.Streams.Single(s => s.Index == raw.StreamIndex);
            var targetMesh = meshes.Single(m => m.Index == mesh.Index);
            var rigid = PatchSkeletonBind.Matrix(model.TransformInfo.Matrices[(int)mesh.TransformIndex].Values)
                * PatchSkeletonBind.Inverse(PatchSkeletonBind.Matrix(transforms.Matrices[(int)targetMesh.TransformIndex].Values));
            // SDK GetMeshData enumerates RawMesh.Materials in section order. The stored
            // section MaterialIndex can be a different draw-table value; it is NOT the BoneInfo remap ordinal.
            var sdkSections=raw with { Sections=raw.Sections.Select((section,ordinal) => section with { MaterialIndex=(uint)ordinal }).ToArray() };
            var byMaterial = CanonicalVertexMaterialResolver.Resolve(sdkSections);
            if (!byMaterial.IsValid) throw new InvalidDataException("Patch 顶点材质映射无效。");
            var changed = raw.Vertices.Select(vertex =>
            {
                token.ThrowIfCancellationRequested();
                var influences = Influences(vertex, raw, model, deltas, byMaterial, rigid);
                var components = vertex.Components.Select(c =>
                {
                    if (c.Type > 3 || c.FloatValues.Length < 3) return c;
                    var input = PatchSkeletonBind.Vector(c.FloatValues);
                    var output = Vector3.Zero;
                    foreach (var (matrix, weight) in influences)
                    {
                        output += weight * (c.Type == 0 ? Vector3.Transform(input, matrix)
                            : c.Type == 1 ? Vector3.TransformNormal(input, Matrix4x4.Transpose(PatchSkeletonBind.Inverse(matrix)))
                            : Vector3.TransformNormal(input, matrix));
                    }
                    if (c.Type != 0 && output.LengthSquared() > 1e-16f) output = Vector3.Normalize(output);
                    if (!float.IsFinite(output.X) || !float.IsFinite(output.Y) || !float.IsFinite(output.Z))
                        throw new InvalidDataException("Patch 网格变换产生非有限顶点。");
                    if (c.Type == 0) maxDisplacement = Math.Max(maxDisplacement, Vector3.Distance(input, output));
                    var values = c.FloatValues.ToArray(); values[0]=output.X; values[1]=output.Y; values[2]=output.Z;
                    return c with { FloatValues = values, RawData = [] };
                }).ToArray();
                return vertex with { Components = components };
            }).ToArray();
            var semantic = raw with { Vertices = changed };
            // Reuse the established ABI encoder, but copy back ONLY geometric components.
            // Its weight normalization must not silently alter the original user's skinning bytes.
            var encoded = new CanonicalMeshPreparation().TryPrepare(semantic, stream);
            if (!encoded.IsValid) throw new InvalidDataException("Patch 顶点编码失败：" + string.Join("；", encoded.Diagnostics.Select(x => x.Message)));
            var finalVertices = raw.Vertices.Select((original, index) =>
            {
                if (original.Data.Length != stream.VertexStride) throw new InvalidDataException("Patch 顶点 stride 不一致。");
                var updated = encoded.Mesh!.Vertices[index]; var bytes = original.Data.ToArray(); var offset = 0;
                foreach (var component in stream.Components)
                {
                    var size = checked((int)component.Size);
                    if (component.Type <= 3) updated.Data.AsSpan(offset,size).CopyTo(bytes.AsSpan(offset,size));
                    offset += size;
                }
                return original with { Data = bytes, Components = semantic.Vertices[index].Components };
            }).ToArray();
            posed.Add(raw with { Vertices = finalVertices }); vertices += finalVertices.Length;
        }
        target = CanonicalCullingBounds.Apply(target with { RawMeshData = posed }, posed, CanonicalCullingBoundsMode.Computed);
        var write = new UnitMeshWriter(allowBoneInfoRelocation:true, allowTransformInfoRelocation:true).Write(target, source.Payload.TocData);
        // Read the writer's real offsets back before changing the variable-length metadata record.
        var tocData = write.TocData;
        var expected = target;
        var serialized = new UnitMeshReader().Read(tocData,write.GpuData);
        if (customization is not null)
        {
            var diagnostics = new List<string>();
            (tocData,expected) = UnitCustomizationRewriter.Rewrite(serialized,tocData,customization,diagnostics);
            if (diagnostics.Count != 0)
                throw new InvalidDataException("Patch 权威 CustomizationInfo 写回失败：" + string.Join("；",diagnostics));
            serialized = new UnitMeshReader().Read(tocData,write.GpuData);
        }
        var context = $"Patch Unit 0x{source.Entry.AssetKey.FileId:x16}";
        var written = UnitMeshSerializationValidator.Validate(expected,tocData,write.GpuData,context);
        var edit = new PatchUnitMeshEditResult(source.Entry,source.Payload,tocData,write.GpuData);
        return new(edit,written,vertices,maxDisplacement,recoveredLods);
    }

    /// <summary>SDK-exported buffers use mesh-local indices. Never subtract VertexOffset on individual indices.</summary>
    public static UnitMeshModel ReadIndexGeometry(PatchUnitMesh source)
    {
        var model=source.Model; var gpu=source.Payload.GpuResourceData;
        var meshes=model.RawMeshData.Select(raw =>
        {
            var mesh=model.Meshes.Single(m => m.Index == raw.MeshInfoIndex);
            var stream=model.Streams.Single(s => s.Index == raw.StreamIndex);
            var stride=stream.IndexBufferType == 1 ? 4 : 2;
            var all=new List<uint[]>();
            foreach(var section in mesh.Sections)
            {
                if(section.NumIndices % 3 != 0) throw new InvalidDataException("Patch 三角形索引数量不是 3 的倍数。");
                var offset=checked((int)(stream.IndexBufferOffset+section.IndexOffset*(uint)stride));
                var length=checked((int)section.NumIndices*stride);
                if(offset<0 || length>gpu.Length-offset) throw new InvalidDataException("Patch 索引缓冲越界。");
                all.Add(Enumerable.Range(0,checked((int)section.NumIndices)).Select(i => stride == 4
                    ? BitConverter.ToUInt32(gpu,offset+i*stride) : BitConverter.ToUInt16(gpu,offset+i*stride)).ToArray());
            }
            var count=(uint)raw.Vertices.Count;
            var baseVertex=mesh.Sections.Min(section => section.VertexOffset);
            var local=all.SelectMany(v => v).All(i => i<count);
            var global=all.SelectMany(v => v).All(i => i>=baseVertex && i-baseVertex<count);
            if(!local && !global) throw new InvalidDataException("Patch 索引缓冲混用局部/全局编号或超出顶点范围。");
            var sections=raw.Sections.Select((section,index) =>
            {
                var indices=all[index];
                uint Value(int i) => local ? indices[i] : indices[i]-baseVertex;
                var triangles=Enumerable.Range(0,indices.Length/3).Select(i => new UnitTriangleIndices(Value(i*3),Value(i*3+1),Value(i*3+2))).ToArray();
                return section with { Triangles=triangles };
            }).ToArray();
            return raw with { Sections=sections,Triangles=sections.SelectMany(section => section.Triangles).ToArray() };
        }).ToArray();
        return model with { RawMeshData=meshes };
    }

    /// <summary>Some exported LODs are byte-identical LOD0 geometry with stale donor palettes.
    /// Recover ONLY provable clones from this same Unit's valid LOD0; never infer weights for different geometry.</summary>
    private static (UnitMeshModel Model,IReadOnlyList<int> Recovered) RecoverExactCloneSkinning(UnitMeshModel model)
    {
        var bones=model.BoneInfos.ToArray(); var rawMeshes=model.RawMeshData.ToArray(); var recovered=new List<int>();
        bool Valid(UnitRawMeshData raw)
        {
            if(raw.LodIndex<0) return true;
            if(raw.LodIndex>=bones.Length) return false;
            var info=bones[raw.LodIndex];
            var map=CanonicalVertexMaterialResolver.Resolve(raw with { Sections=raw.Sections.Select((s,i)=>s with{MaterialIndex=(uint)i}).ToArray() });
            foreach(var vertex in raw.Vertices)
            {
                var weights=vertex.Components.SingleOrDefault(c=>c.Type==7 && c.Index==0)?.FloatValues;
                var indices=vertex.Components.Where(c=>c.Type==6).OrderBy(c=>c.Index).SelectMany(c=>c.UIntValues).ToArray();
                if(weights is null || indices.Length==0 || !weights.Any(w=>w>0)) continue;
                if(!map.TryGetMaterial(vertex.Index,out var material)) return false;
                var remap=info.Remaps.SingleOrDefault(r=>r.MaterialIndex==material);
                if(remap is null) return false;
                for(var i=0;i<Math.Min(weights.Length,indices.Length);i++)
                    if(weights[i]>0 && (indices[i]>=remap.FakeIndices.Count || remap.FakeIndices[(int)indices[i]]>=info.RealIndices.Count)) return false;
            }
            return true;
        }
        for(var i=0;i<rawMeshes.Length;i++)
        {
            var raw=rawMeshes[i]; if(Valid(raw)) continue;
            var source=rawMeshes.SingleOrDefault(r=>r.LodIndex==0 && Valid(r) && ExactClone(r,raw,model));
            if(source is null) throw new InvalidDataException($"Patch LOD{raw.LodIndex} 蒙皮 remap 无效，且不是本 Unit 的有效 LOD0 精确克隆；不猜测修复。");
            var validBone=bones[source.LodIndex];
            bones[raw.LodIndex]=bones[raw.LodIndex] with { NumBones=validBone.NumBones,RealIndices=validBone.RealIndices,
                BoneMatrices=validBone.BoneMatrices,Remaps=validBone.Remaps };
            var targetStream=model.Streams.Single(s=>s.Index==raw.StreamIndex);
            var vertices=raw.Vertices.Select((vertex,j)=>
            {
                var bytes=vertex.Data.ToArray(); var offset=0;
                foreach(var c in targetStream.Components)
                {
                    var size=checked((int)c.Size);
                    if(c.Type is 6 or 7) source.Vertices[j].Data.AsSpan(offset,size).CopyTo(bytes.AsSpan(offset,size));
                    offset+=size;
                }
                return vertex with { Data=bytes,Components=vertex.Components.Select(c=>c.Type is 6 or 7
                    ? source.Vertices[j].Components.Single(s=>s.Type==c.Type && s.Index==c.Index) : c).ToArray() };
            }).ToArray();
            rawMeshes[i]=raw with { Vertices=vertices }; recovered.Add(raw.LodIndex);
        }
        return (model with { BoneInfos=bones,RawMeshData=rawMeshes },recovered.Distinct().ToArray());
    }

    private static bool ExactClone(UnitRawMeshData a,UnitRawMeshData b,UnitMeshModel model)
    {
        if(a.Vertices.Count!=b.Vertices.Count || a.Sections.Count!=b.Sections.Count) return false;
        if(!a.Sections.Zip(b.Sections).All(p=>p.First.Triangles.SequenceEqual(p.Second.Triangles))) return false;
        var am=model.Meshes.Single(m=>m.Index==a.MeshInfoIndex); var bm=model.Meshes.Single(m=>m.Index==b.MeshInfoIndex);
        if(!model.TransformInfo.Matrices[(int)am.TransformIndex].Values.Zip(model.TransformInfo.Matrices[(int)bm.TransformIndex].Values).All(p=>Math.Abs(p.First-p.Second)<2e-5f)) return false;
        var sa=model.Streams.Single(s=>s.Index==a.StreamIndex);var sb=model.Streams.Single(s=>s.Index==b.StreamIndex);
        if(sa.VertexStride!=sb.VertexStride || !sa.Components.Select(c=>(c.Type,c.Format,c.Index,c.Size)).SequenceEqual(sb.Components.Select(c=>(c.Type,c.Format,c.Index,c.Size)))) return false;
        return a.Vertices.Zip(b.Vertices).All(p=>p.First.Components.Where(c=>c.Type is not (6 or 7)).Zip(p.Second.Components.Where(c=>c.Type is not (6 or 7)))
            .All(c=>c.First.Type==c.Second.Type && c.First.Index==c.Second.Index && c.First.RawData.SequenceEqual(c.Second.RawData)));
    }

    private static IReadOnlyList<(Matrix4x4 Matrix,float Weight)> Influences(UnitRawVertexRecord vertex,
        UnitRawMeshData mesh, UnitMeshModel model, IReadOnlyDictionary<int,Matrix4x4[]> deltas,
        CanonicalVertexMaterialMap materials, Matrix4x4 rigid)
    {
        var indices = vertex.Components.Where(c => c.Type == 6).OrderBy(c => c.Index).SelectMany(c => c.UIntValues).ToArray();
        var weightsComponent = vertex.Components.SingleOrDefault(c => c.Type == 7 && c.Index == 0);
        if (indices.Length == 0 && weightsComponent is null) return [(rigid,1)];
        if (indices.Length == 0 || weightsComponent is null || !deltas.TryGetValue(mesh.LodIndex,out var matrices))
            throw new InvalidDataException("Patch 蒙皮网格缺少有效的 bone indices、weights 或 LOD bind。");
        var weights = weightsComponent.FloatValues.Length > 0 ? weightsComponent.FloatValues
            : weightsComponent.UIntValues.Select(w => w/255f).ToArray();
        if (weights.Length == 1 && indices.Length == 4) weights = [weights[0],0,0,0];
        if (weights.Length != indices.Length || weights.Any(w => !float.IsFinite(w) || w < 0))
            throw new InvalidDataException("Patch 蒙皮权重/索引数量不一致。");
        var sum = weights.Sum();
        if (sum <= 1e-8f) return [(rigid,1)];
        if (!materials.TryGetMaterial(vertex.Index, out var material))
            throw new InvalidDataException("有权重的 Patch 顶点没有所属材质，不能猜测 BoneInfo remap。");
        var info = model.BoneInfos[mesh.LodIndex];
        var remap = info.Remaps.SingleOrDefault(r => r.MaterialIndex == material)
            ?? throw new InvalidDataException("Patch 缺少顶点实际材质的 BoneInfo remap。");
        var result = new List<(Matrix4x4,float)>();
        for (var i = 0; i < weights.Length; i++)
        {
            if (weights[i] == 0) continue;
            if (indices[i] >= remap.FakeIndices.Count || remap.FakeIndices[(int)indices[i]] >= matrices.Length)
                throw new InvalidDataException($"Patch 顶点骨索引越界：mesh={mesh.MeshInfoIndex}, lod={mesh.LodIndex}, vertex={vertex.Index}, material={material}, fake={indices[i]}, remap={remap.FakeIndices.Count}, palette={matrices.Length}, indices=[{string.Join(',',indices)}], weights=[{string.Join(',',weights)}]。");
            result.Add((matrices[remap.FakeIndices[(int)indices[i]]],weights[i]/sum));
        }
        return result;
    }

    private static Matrix4x4 ReadMatrix(byte[] raw)
    {
        if (raw.Length != 64) throw new InvalidDataException("Patch inverse-joint 矩阵长度不是 64。");
        return PatchSkeletonBind.Matrix(Enumerable.Range(0,16).Select(i => BitConverter.ToSingle(raw,i*4)).ToArray());
    }
}
