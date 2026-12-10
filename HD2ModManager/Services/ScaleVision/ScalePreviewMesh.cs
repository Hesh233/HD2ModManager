using System.IO;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;
using HD2ModCore.Infrastructure;
using HD2SourceModel;

namespace HD2ModManager.Services;

/// <summary>
/// 倍率视界左侧视口的几何数据。顶点按真实米制摆放：脚底 y=0、水平居中，身高不再归一化到固定值；
/// Source VPK 的英寸坐标乘 <see cref="SourceInchesToMetres"/>，Patch 网格本身就是米。
/// 用户倍率由视口控件的 Transform 施加，因此改倍率时摄像机完全不动。
/// <para>只保留位置与三角形索引，不加载任何贴图/UV/法线。</para>
/// </summary>
internal sealed record ScalePreviewMesh(
    double[] Positions,
    int[] Indices,
    string SourceDescription,
    int OriginalVertexCount,
    int OriginalTriangleCount)
{
    /// <summary>B-01 全部 unit 合成顶点 bbox 的真实 Z 跨度（米），右侧静态图按此身高摆放。</summary>
    internal const double RefHeight = 1.89778;

    /// <summary>Source 引擎顶点单位是英寸；转换管线（Retargeter）也用这个系数转成米。</summary>
    internal const double SourceInchesToMetres = 0.0254;
}

/// <summary>把「当前决策的是哪个模型、从哪读几何」送到倍率弹窗，不改任何既有委托签名。</summary>
internal sealed record ScaleVisionRequest(
    string ModelName,
    Func<CancellationToken, Task<ScalePreviewMesh?>> LoadAsync, string? SourceVpk = null);

internal static class ScaleVisionContext
{
    private static readonly AsyncLocal<ScaleVisionRequest?> CurrentRequest = new();

    internal static ScaleVisionRequest? Current => CurrentRequest.Value;

    internal static IDisposable Set(ScaleVisionRequest? request)
    {
        var previous = CurrentRequest.Value;
        CurrentRequest.Value = request;
        return new Restore(previous);
    }

    private sealed class Restore(ScaleVisionRequest? previous) : IDisposable
    {
        public void Dispose() => CurrentRequest.Value = previous;
    }
}

/// <summary>从 VPK 或 Patch 解析真实米制几何，脚底对齐后交给视口。</summary>
internal static class ScalePreviewLoader
{
    // Keep normal LOD0 surfaces intact; independent triangle sampling below this
    // made the actual Studio export look like a cloud of points. Freeze the mesh once;
    // typing changes only its ScaleTransform3D. Cap exceptional inputs to bound rendering cost.
    private const int MaxTriangles = 180_000;

    internal static Task<ScalePreviewMesh?> FromVpkAsync(string vpkPath, CancellationToken ct)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            using var archive = VpkArchive.Open(vpkPath);
            var files = SourceModelLocator.Resolve(archive, null);
            var model = SourceModelReader.Read(archive.Read(files.Mdl));
            var vertices = SourceVertexReader.Read(archive.Read(files.Vvd), out _, out _);
            var indexes = SourceIndexReader.Read(archive.Read(files.Vtx), out _, out _);
            var geometry = SourceGeometryBuilder.Build(model, vertices, indexes);
            return Build(
                geometry.Vertices.Select(v => (v.Position.X, v.Position.Y, v.Position.Z)).ToArray(),
                geometry.Triangles.Select(t => (t.A, t.B, t.C)).ToArray(),
                $"来源模型：{Path.GetFileName(vpkPath)}", ScalePreviewMesh.SourceInchesToMetres, ct);
        }, ct);

    internal static async Task<ScalePreviewMesh?> FromPatchGroupAsync(PatchSkeletonZipGroup group, CancellationToken ct)
    {
        var models = group.Scan.ArmorUnits.Select(unit => unit.Model).ToList();
        // The preview needs geometry, not a vanilla equipment identity. Only the
        // Studio path may preview generated Unit IDs; this does not authorize rekeying them.
        if (group.IsPhysBoneStudioExport)
        {
            var reader = new PatchUnitMeshReader();
            foreach (var unresolved in group.Scan.UnresolvedUnits)
            {
                ct.ThrowIfCancellationRequested();
                var unit = await reader.ReadAsync(unresolved.Entry, group.Scan.Entries,
                    PatchUnitDependencyPolicy.AllowExternalCompositeReference, ct).ConfigureAwait(false);
                var model = PatchSkeletonMeshConverter.ReadIndexGeometry(unit);
                if (!PatchArmorModelScanner.HasOnlyTinyVisibleMeshes(model)) models.Add(model);
            }
        }
        return await FromPatchModelsAsync(models, ct).ConfigureAwait(false);
    }

    internal static Task<ScalePreviewMesh?> FromPatchModelsAsync(
        IReadOnlyList<UnitMeshModel> models, CancellationToken ct)
        => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var positions = new List<(double X, double Y, double Z)>();
            var triangles = new List<(int A, int B, int C)>();
            foreach (var model in models)
            {
                foreach (var raw in model.RawMeshData)
                {
                    // 与转换/扫描口径一致：只取 Unit 资源键（Blender Z_ObjectID）已认定为护甲的
                    // Unit 中，LOD0 且 IsVisualMesh 的真实渲染网格。LodIndex=-1 是 culling 代理，
                    // SDK 导出里它常是包围球/胶囊，不能当模型轮廓画出来。
                    if (raw.LodIndex != 0) continue;
                    var mesh = model.Meshes.FirstOrDefault(m => m.Index == raw.MeshInfoIndex);
                    if (mesh is null || !mesh.SemanticInfo.IsVisualMesh) continue;
                    if (!UnitGeometryFactsBuilder.HasRenderableGeometry(raw)) continue;

                    var matrix = MeshMatrix(model, mesh.TransformIndex);
                    var local = new Dictionary<int, int>();
                    foreach (var vertex in raw.Vertices)
                    {
                        var component = vertex.Components.FirstOrDefault(
                            c => c.Type == 0 && c.Index == 0 && c.FloatValues.Length >= 3);
                        if (component is null) continue;
                        if (local.ContainsKey((int)vertex.Index)) continue;
                        var p = TransformPoint(matrix,
                            component.FloatValues[0], component.FloatValues[1], component.FloatValues[2]);
                        local[(int)vertex.Index] = positions.Count;
                        positions.Add(p);
                    }
                    foreach (var tri in raw.Triangles)
                    {
                        if (local.TryGetValue((int)tri.A, out var a)
                            && local.TryGetValue((int)tri.B, out var b)
                            && local.TryGetValue((int)tri.C, out var c))
                            triangles.Add((a, b, c));
                    }
                }
            }
            return Build(positions.ToArray(), triangles.ToArray(),
                $"Patch 护甲模型（{models.Count} 个 Unit）", unitsToMetres: 1.0, ct);
        }, ct);

    /// <summary>SDK 的 mesh.TransformIndex 把网格局部顶点摆到 Unit 世界坐标；缺少索引时按单位矩阵处理。</summary>
    private static float[] MeshMatrix(UnitMeshModel model, uint transformIndex)
    {
        float[] Identity() => [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
        if (transformIndex >= (uint)model.TransformInfo.Matrices.Count) return Identity();
        var v = model.TransformInfo.Matrices[(int)transformIndex].Values;
        return v.Count == 16 ? v.ToArray() : Identity();
    }

    /// <summary>与 System.Numerics.Vector3.Transform 相同的行向量仿射变换，但不在 GUI 程序集引入新引用。</summary>
    private static (double X, double Y, double Z) TransformPoint(float[] m, double x, double y, double z)
    {
        var px = x * m[0] + y * m[4] + z * m[8] + m[12];
        var py = x * m[1] + y * m[5] + z * m[9] + m[13];
        var pz = x * m[2] + y * m[6] + z * m[10] + m[14];
        var pw = x * m[3] + y * m[7] + z * m[11] + m[15];
        return Math.Abs(pw - 1) < 1e-9 ? (px, py, pz) : (px / pw, py / pw, pz / pw);
    }

    private static ScalePreviewMesh? Build(
        (double X, double Y, double Z)[] source,
        (int A, int B, int C)[] triangles,
        string description,
        double unitsToMetres,
        CancellationToken ct)
    {
        if (source.Length == 0 || triangles.Length == 0) return null;
        var minX = source.Min(p => p.X); var maxX = source.Max(p => p.X);
        var minY = source.Min(p => p.Y); var maxY = source.Max(p => p.Y);
        var minZ = source.Min(p => p.Z); var maxZ = source.Max(p => p.Z);
        var height = (maxZ - minZ) * unitsToMetres;
        if (height <= 1e-6 || !double.IsFinite(height)) return null;

        var stride = Math.Max(1, (int)Math.Ceiling(triangles.Length / (double)MaxTriangles));
        // 不再按身高归一化：保留模型在转换管线里的真实米制尺寸，倍率 1 时与 B-01 参考图直接可比。
        var factor = unitsToMetres;
        var centerX = (minX + maxX) / 2;
        var centerY = (minY + maxY) / 2;
        var mapping = new Dictionary<int, int>();
        var positions = new List<double>();
        var indices = new List<int>();
        for (var i = 0; i < triangles.Length; i += stride)
        {
            ct.ThrowIfCancellationRequested();
            var tri = triangles[i];
            if ((uint)tri.A >= source.Length || (uint)tri.B >= source.Length || (uint)tri.C >= source.Length) continue;
            indices.Add(MapVertex(tri.A));
            indices.Add(MapVertex(tri.B));
            indices.Add(MapVertex(tri.C));
        }

        int MapVertex(int src)
        {
            if (mapping.TryGetValue(src, out var dst)) return dst;
            var p = source[src];
            dst = positions.Count / 3;
            // Source/HD2 都是 Z 向上；WPF 视口用 Y 向上，所以 (X, Z, Y)。
            positions.Add((p.X - centerX) * factor);
            positions.Add((p.Z - minZ) * factor);
            positions.Add((p.Y - centerY) * factor);
            mapping[src] = dst;
            return dst;
        }
        return indices.Count >= 3
            ? new ScalePreviewMesh(positions.ToArray(), indices.ToArray(), description, source.Length, triangles.Length)
            : null;
    }
}
