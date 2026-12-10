using System.Buffers.Binary;
using System.IO.Compression;
using HD2ModAdaptation.PatchReconstruction.UnitMesh;
using HD2ModCore.Infrastructure;
using Xunit;

namespace HD2ModCore.Tests;
public sealed class PatchSkeletonZipSourceTests
{
    [Fact] public async Task DisabledToggleDoesNotInspectOrUnpackEvenAnInvalidZip()
    {
        using var f=new Fixture();var path=Path.Combine(f.Root,"broken.zip");File.WriteAllText(path,"not a zip");
        Assert.Null(await PatchSkeletonZipSource.TryPrepareAsync(path,false));
        Assert.Single(Directory.GetFileSystemEntries(f.Root));
    }
    [Fact] public async Task ZipWithoutPatchRemainsOrdinaryImport()
    {
        using var f=new Fixture();var path=f.Zip(("README.md",new byte[]{1,2}));
        Assert.Null(await PatchSkeletonZipSource.TryPrepareAsync(path,true));
    }
    [Fact] public async Task VpkSourceHasPriorityEvenWhenPatchFilesArePresent()
    {
        using var f=new Fixture();var path=f.Zip(("model.vpk",new byte[]{1}),("a.patch_0",new byte[]{2}));
        Assert.Null(await PatchSkeletonZipSource.TryPrepareAsync(path,true));
    }
    [Fact] public async Task UnknownUnitKeyRequiresExplicitDecisionWithoutPayloadFallback()
    {
        using var f=new Fixture();var path=f.Zip(("9ba626afa44a3aa3.patch_0",Patch(new byte[96],0x9ba626afa44a3aa3)));
        using var source=await PatchSkeletonZipSource.TryPrepareAsync(path,true);
        Assert.NotNull(source);
        var scan=Assert.Single(source.Groups).Scan;
        Assert.False(scan.HasArmorModel);
        Assert.True(scan.RequiresDecision);
        Assert.Equal(0x9ba626afa44a3aa3UL,Assert.Single(scan.UnresolvedUnits).Entry.AssetKey.FileId);
    }
    [Fact]
    public async Task StudioMarkerAndBundledConfigAreScopedToEachModelDirectory()
    {
        using var f = new Fixture();
        var patch = Patch(new byte[96], 0x642cca7928270001);
        var marker = """{"format":"HD2-PhysBoneStudio","version":1}"""u8.ToArray();
        var path = f.Zip(("bundle/a/sectional/642cca7928270000.patch_0", patch),
            ("bundle/a/sectional/physbone-studio-export.json", marker),
            ("bundle/a/config.toml", [1]), ("bundle/config.toml", [2]), ("config.toml", [3]),
            ("bundle/b/642cca7928270000.patch_0", patch), ("other/c/642cca7928270000.patch_0", patch));
        using var source = await PatchSkeletonZipSource.TryPrepareAsync(path, true);
        Assert.NotNull(source);
        var a = Assert.Single(source.Groups, g => g.Name == "a");
        var b = Assert.Single(source.Groups, g => g.Name == "b");
        var c = Assert.Single(source.Groups, g => g.Name == "c");
        Assert.True(a.IsPhysBoneStudioExport);
        Assert.False(b.IsPhysBoneStudioExport);
        Assert.False(c.IsPhysBoneStudioExport);
        Assert.Equal(Path.Combine(source.ExtractedRoot, "bundle", "a", "config.toml"), a.BundledConfigPath);
        Assert.Equal(Path.Combine(source.ExtractedRoot, "bundle", "config.toml"), b.BundledConfigPath);
        Assert.Equal(Path.Combine(source.ExtractedRoot, "config.toml"), c.BundledConfigPath);
    }

    [Fact]
    public async Task CorruptLegacyCarrierIsSelectableButRejectedBeforeStagingRigs()
    {
        using var f = new Fixture();
        const string name = "642cca7928270000.patch_0";
        var badCarrier = new byte[56];
        "HD2PBFT1"u8.CopyTo(badCarrier);
        var path = f.Zip((name, Patch(new byte[96], 0x642cca7928270001)), (name + ".gpu_resources", badCarrier));
        using var source = await PatchSkeletonZipSource.TryPrepareAsync(path, true);
        var group = Assert.Single(source!.Groups);
        Assert.True(group.IsPhysBoneStudioExport);
        var output = Directory.CreateDirectory(Path.Combine(f.Root, "rigs"));
        await Assert.ThrowsAsync<InvalidDataException>(() => PhysBoneStudioPatch.StageRigSidecarsAsync(
            group.Directory, Path.Combine(group.Directory, name), output.FullName, default));
        Assert.Empty(output.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task SingleRemainingRigIsRejectedBeforeWritingAnySidecar()
    {
        using var f = new Fixture();
        const string name = "642cca7928270000.patch_0";
        File.WriteAllBytes(Path.Combine(f.Root, PhysBoneStudioPatch.SpringFile), "HD2SRG01"u8.ToArray());
        var output = Directory.CreateDirectory(Path.Combine(f.Root, "rigs"));
        await Assert.ThrowsAsync<InvalidDataException>(() => PhysBoneStudioPatch.StageRigSidecarsAsync(
            f.Root, Path.Combine(f.Root, name), output.FullName, default));
        Assert.Empty(output.EnumerateFileSystemInfos());
    }

    [Theory][InlineData("../escape.txt")][InlineData("/absolute.txt")][InlineData("C:/outside.txt")][InlineData("folder/../../escape.txt")][InlineData("safe.txt:stream")]
    public async Task ZipTraversalAndAlternateStreamsAreRejected(string name)
    {
        using var f=new Fixture();var path=f.Zip((name,new byte[]{1}),("a.patch_0",new byte[]{2}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>PatchSkeletonZipSource.TryPrepareAsync(path,true));
        Assert.Single(Directory.GetFileSystemEntries(f.Root));
    }
    [Fact] public async Task CaseInsensitiveDuplicateEntriesAreRejected()
    {
        using var f=new Fixture();var path=f.Zip(("a.patch_0",new byte[]{1}),("A.patch_0",new byte[]{2}));
        await Assert.ThrowsAsync<InvalidDataException>(()=>PatchSkeletonZipSource.TryPrepareAsync(path,true));
    }
    [Fact] public async Task SymbolicLinkEntryIsRejected()
    {
        using var f=new Fixture();var path=Path.Combine(f.Root,"link.zip");
        using(var z=ZipFile.Open(path,ZipArchiveMode.Create))
        { var entry=z.CreateEntry("a.patch_0");entry.ExternalAttributes=unchecked((int)0xa1ff0000);using var w=new StreamWriter(entry.Open());w.Write("target"); }
        await Assert.ThrowsAsync<InvalidDataException>(()=>PatchSkeletonZipSource.TryPrepareAsync(path,true));
    }
    [Fact] public async Task CancellationBeforeInspectionCreatesNothing()
    {
        using var f=new Fixture();var path=f.Zip(("a.patch_0",new byte[]{1}));using var cts=new CancellationTokenSource();cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>PatchSkeletonZipSource.TryPrepareAsync(path,true,cts.Token));
        Assert.Single(Directory.GetFileSystemEntries(f.Root));
    }
    [Theory][InlineData("Helmet",true)][InlineData("Hip",true)][InlineData("Hips",true)][InlineData("Torso",true)]
    [InlineData("LeftArm",true)][InlineData("RightLeg",true)][InlineData("LeftShoulder",true)][InlineData("Cape",false)]
    [InlineData("Weapon",false)][InlineData("",false)]
    public void ActualUnitCustomizationDecidesArmorNotZipName(string slot,bool expected)
        =>Assert.Equal(expected,PatchArmorModelScanner.IsArmor(new("HelldiverCustomizationBodyType_Any","HelldiverCustomizationSlot_"+slot,
            "HelldiverCustomizationWeight_Medium","HelldiverCustomizationPieceType_Armor")));
    [Theory][InlineData("a.patch_0",true)][InlineData("a.PATCH_12",true)][InlineData("a.patch_0.gpu_resources",false)]
    [InlineData("a.patch_0.stream",false)][InlineData("a.patch_-1",false)][InlineData("armor.zip",false)]
    public void PatchDetectionExcludesSidecarsAndNegativeIndices(string name,bool expected)
        =>Assert.Equal(expected,PatchArmorModelScanner.IsPatchFile(name));
    [Fact] public void HeaderCustomizationCanBeReadWithoutAnyMeshTables()
    {
        var toc=new byte[1024];BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(0x4c),128);
        using(var writer=new BinaryWriter(new MemoryStream(toc,true)))
        {
            writer.BaseStream.Position=152;
            foreach(var text in new[]{"HelldiverCustomizationBodyType_Any","HelldiverCustomizationSlot_Helmet","HelldiverCustomizationWeight_Medium","HelldiverCustomizationPieceType_Armor"})
            { var bytes=System.Text.Encoding.UTF8.GetBytes(text);writer.Write((uint)bytes.Length);writer.Write(bytes);writer.BaseStream.Position+=12; }
        }
        Assert.True(PatchArmorModelScanner.IsArmor(PatchArmorModelScanner.ReadCustomization(toc)));
        BinaryPrimitives.WriteUInt32LittleEndian(toc.AsSpan(0x4c),uint.MaxValue);
        Assert.Equal(UnitCustomizationInfo.Empty,PatchArmorModelScanner.ReadCustomization(toc));
    }
    [Fact] public void MicrometreShellIsHiddenEvenWithNonzeroTriangleArea()
    {
        var positions=new[]{new float[]{0,0,0},new float[]{0.000003f,0,0},new float[]{0,0.000004f,0}};
        var vertices=positions.Select((v,i)=>new UnitRawVertexRecord((uint)i,[],[new(0,"position",2,"vec3_float",0,v,[],[])])).ToArray();
        var mesh=new UnitMeshInfo(0,0,0,0,0,0,1,0,1,0,UnitMeshSemanticInfo.Empty(0,0),[],[]);
        var raw=new UnitRawMeshData(0,0,0,0,[new(0,0,[new(0,1,2)])],[new(0,1,2)],vertices);
        var model=new UnitMeshModel(0,0,0,0,0,0,0,0,0,0,UnitCustomizationInfo.Empty,[],[],[mesh],[],[],[raw]);
        Assert.True(PatchArmorModelScanner.HasOnlyTinyVisibleMeshes(model));
        var larger=vertices.ToArray();larger[1]=larger[1] with{Components=[larger[1].Components[0] with{FloatValues=[0.01f,0,0]}]};
        Assert.False(PatchArmorModelScanner.HasOnlyTinyVisibleMeshes(model with{RawMeshData=[raw with{Vertices=larger}]}));
    }
    private static byte[] Patch(byte[] payload,ulong fileId=1)
    {
        const int type=60,entry=92,start=172;var data=new byte[start+payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(data,0xf0000011);BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4),1);BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8),1);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(type+8),PatchUnitMeshReader.UnitTypeId);BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(type+16),1);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(entry),fileId);BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(entry+8),PatchUnitMeshReader.UnitTypeId);
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(entry+16),start);BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(entry+56),(uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(entry+76),1);payload.CopyTo(data,start);return data;
    }
    private sealed class Fixture:IDisposable
    {
        public string Root{get;}=Path.Combine(Path.GetFullPath(Path.GetTempPath()),"hd2-patch-test-"+Guid.NewGuid().ToString("N"));
        public Fixture()=>Directory.CreateDirectory(Root);
        public string Zip(params (string Name,byte[] Bytes)[] entries)
        {
            var path=Path.Combine(Root,"test.zip");using var z=ZipFile.Open(path,ZipArchiveMode.Create);
            foreach(var (name,bytes) in entries){using var w=z.CreateEntry(name).Open();w.Write(bytes);}return path;
        }
        public void Dispose()
        {
            var target=Path.GetFullPath(Root);
            if(!Path.GetDirectoryName(target)!.Equals(Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(target).StartsWith("hd2-patch-test-",StringComparison.Ordinal))throw new InvalidOperationException("Unsafe test cleanup");
            Directory.Delete(target,true);
        }
    }
}
