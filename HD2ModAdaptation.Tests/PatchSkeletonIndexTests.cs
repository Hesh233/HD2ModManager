using HD2ModAdaptation.PatchReconstruction;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModAdaptation.PatchReconstruction.UnitMesh.SingleSkeleton;
using Xunit;

namespace HD2ModAdaptation.Tests;
public sealed class PatchSkeletonIndexTests
{
    private static PatchUnitMesh Fixture(uint offset,params ushort[] indices)
    {
        var section=new UnitMeshSectionInfo(0,0,123,offset,10,0,(uint)indices.Length,0);
        var mesh=new UnitMeshInfo(0,0,1,0,0,0,1,0,1,0,UnitMeshSemanticInfo.Empty(0,0),[123],[section]);
        var stream=new UnitStreamInfo(0,0,0,0,0,10,12,0,(uint)indices.Length,0,0,120,0,(uint)indices.Length*2,[]);
        var vertices=Enumerable.Range(0,10).Select(i=>new UnitRawVertexRecord((uint)i,new byte[12],[])).ToArray();
        var raw=new UnitRawMeshData(0,1,0,0,[new(0,123,[new(0,0,0)])],[new(0,0,0)],vertices);
        var model=new UnitMeshModel(0,0,0,0,0,0,0,0,0,0,UnitCustomizationInfo.Empty,[],[stream],[mesh],[],[],[raw]);
        var entry=new PatchTocEntry(new(PatchUnitMeshReader.UnitTypeId,1),"test.patch_0","test.patch_0");
        return new(entry,new(entry,[],[],indices.SelectMany(BitConverter.GetBytes).ToArray()),model);
    }
    [Fact] public void LocalIndicesAboveVertexOffsetAreNotIndividuallySubtracted()
    {
        var result=PatchSkeletonMeshConverter.ReadIndexGeometry(Fixture(5,4,5,6));
        Assert.Equal(new UnitTriangleIndices(4,5,6),result.RawMeshData[0].Triangles[0]);
    }
    [Fact] public void ProvenGlobalBufferIsRebasedOnceForWholeBuffer()
    {
        var result=PatchSkeletonMeshConverter.ReadIndexGeometry(Fixture(10,11,12,13));
        Assert.Equal(new UnitTriangleIndices(1,2,3),result.RawMeshData[0].Triangles[0]);
    }
    [Fact] public void MixedIndexModesAreRejectedRatherThanGuessed()
        =>Assert.Throws<InvalidDataException>(()=>PatchSkeletonMeshConverter.ReadIndexGeometry(Fixture(10,0,11,14)));
    [Fact] public void IncompleteTrianglesAreRejected()
        =>Assert.Throws<InvalidDataException>(()=>PatchSkeletonMeshConverter.ReadIndexGeometry(Fixture(0,1,2)));
    [Fact] public void SourceGeometryRemainsUnmodified()
    {
        var source=Fixture(5,4,5,6);var bytes=source.Payload.GpuResourceData.ToArray();
        _=PatchSkeletonMeshConverter.ReadIndexGeometry(source);
        Assert.Equal(bytes,source.Payload.GpuResourceData);Assert.Equal(new UnitTriangleIndices(0,0,0),source.Model.RawMeshData[0].Triangles[0]);
    }
}
