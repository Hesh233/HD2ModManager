using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using HD2ModCore.Domain;
using HD2ModCore.Infrastructure;
using Xunit;

namespace HD2ModCore.Tests;

public sealed class R27PhysicsDeploymentTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "hd2-r27-tests-" + Guid.NewGuid().ToString("N"));
    private const string A = "9ba626afa44a3aa3", B = "18235e0c9ec0e636";
    private const ulong Unit = 0xe0a48d0be9a7453f, Lua = 0xa14e8dfa2cd117e2, Phys = 0x14950b033ceb3511;
    private const ulong Avatar = 0xf6fa9314f44595d6;
    private const string Slot = "local __hd2_deploy = nil -- HD2-R27-DEPLOYMENT-V1";

    [Theory]
    [InlineData("winner", true)]
    [InlineData("no-rig-override", false)]
    [InlineData("different-archive", false)]
    [InlineData("duplicate-in-patch", false)]
    [InlineData("bad-digest", false)]
    public async Task WritesOnlyProvenOriginalsAndKeepsSourcePatch(string scenario, bool expected)
    {
        var template = Template();
        var source = await File.ReadAllBytesAsync(template.SourcePath);
        var first = Model(A, 3, true, scenario == "bad-digest", scenario == "duplicate-in-patch");
        List<DeploymentPatchMapping> list = [template, .. first];
        if (scenario == "no-rig-override") list.AddRange(Model(A, 21, false));
        if (scenario == "different-archive") list.AddRange(Model(B, 8, true));
        var plan = Plan(list);
        var result = await R27PhysicsDeployment.PrepareAsync(plan, Path.Combine(root, "cache"), default);
        var mapping = result.PatchMappings.Single(m => m.TargetPath == template.TargetPath);
        Assert.NotEqual(template.SourcePath, mapping.SourcePath);
        Assert.Equal(mapping.SourcePath, result.Operations.Single(o => o.TargetPath == template.TargetPath).SourcePath);
        var phys = await SourceForAsync(mapping.SourcePath, Phys);
        Assert.Contains("path='data/9ba626afa44a3aa3.patch_42'", phys);
        Assert.Equal(expected, phys.Contains("['0123456789abcdef']=1", StringComparison.Ordinal));
        Assert.DoesNotContain(Slot, phys);
        Assert.Equal(source, await File.ReadAllBytesAsync(template.SourcePath));
    }

    [Fact]
    public async Task RegisteredUnitGetsExactRangeAndOnlyPresentRequestedAnimationKeys()
    {
        var template = Template(true);
        var models = Model(A, 3, true);
        var animation = Map(B, 17, "animation");
        WritePatch(animation.SourcePath, [(0x931e336d7646cc26, 0x0123456789abcdef, [1]), (0xa486d4045106165c, 0x11, [5]), (0x931e336d7646cc26, 0x7777, [2])]);
        var result = await R27PhysicsDeployment.PrepareAsync(Plan([template, .. models, animation]), Path.Combine(root, "cache"), default);
        var mapping = result.PatchMappings.Single(m => m.TargetPath == template.TargetPath);
        var phys = await SourceForAsync(mapping.SourcePath, Phys);
        Assert.Contains("['0123456789abcdef']={index=3,tocPath='data/9ba626afa44a3aa3.patch_3'", phys);
        Assert.DoesNotContain("['0123456789abcdef']=1", phys); // Identical TOC uses the registered spring only.
        var avatar = await SourceForAsync(mapping.SourcePath, Avatar);
        Assert.Contains("931e336d7646cc260123456789abcdef", avatar);
        Assert.Contains("a486d4045106165c0000000000000011", avatar);
        Assert.DoesNotContain("931e336d7646cc260000000000007777", avatar);
        Assert.DoesNotContain("931e336d7646cc260000000000000022", avatar);
    }

    [Fact]
    public async Task OldCompanionIsUnchangedAndCannotCoexistWithMarkedGeneration()
    {
        var old = Map(A, 1, "old-physical");
        WritePatch(old.SourcePath, [(Lua, Phys, Script("-- HD2-Addon: mods/hd2modmanager/physbone\nreturn {}"))]);
        var plan = Plan([old]);
        Assert.Same(plan, await R27PhysicsDeployment.PrepareAsync(plan, root, default));
        await Assert.ThrowsAsync<InvalidDataException>(() => R27PhysicsDeployment.PrepareAsync(Plan([old, Template()]), root, default).AsTask());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SameSizeWinningOverrideRequiresDifferentExactTocAndVerifiedSpring(bool hasSpring)
    {
        var template = Template(true);
        var older = Model(A, 3, true);
        var winner = Model(A, 8, hasSpring, changedToc: true);
        var result = await R27PhysicsDeployment.PrepareAsync(Plan([template, .. older, .. winner]), Path.Combine(root, "cache"), default);
        var mapping = result.PatchMappings.Single(m => m.TargetPath == template.TargetPath);
        var phys = await SourceForAsync(mapping.SourcePath, Phys);
        Assert.Equal(hasSpring, phys.Contains("['0123456789abcdef']=1", StringComparison.Ordinal));
        Assert.Equal(hasSpring, phys.Contains("originalOverrides={\n['0123456789abcdef']=true,", StringComparison.Ordinal));
        Assert.DoesNotContain("patch_3'", phys);
    }

    [Theory]
    [InlineData("mdl3", true)]
    [InlineData("chef-split", true)]
    [InlineData("wrong-physical", false)]
    [InlineData("wrong-vrd", false)]
    [InlineData("wrong-host", false)]
    [InlineData("duplicate-slots", false)]
    [InlineData("competing-patch", false)]
    public async Task NativeFirstRecognizesOnlyCompleteMdl3Hosting(string scenario, bool accepted)
    {
        var template = Map(A, 42, "r29");
        var chef = scenario == "chef-split";
        const string routeSlot = "local route = nil -- HD2-NATIVE-FIRST-V1";
        const string config = "-- HD2-R18-Config: ";
        const string avatarHead = "-- HD2-Addon: mods/hd2modmanager/armor_animation_route_r18\n";
        const string phys = "-- HD2-R29-MDL3-Hosted: physbone v1\nreturn nil\n";
        const string vrd = "-- HD2-R29-MDL3-Hosted: vrd-control v1\nreturn nil\n";
        var source = avatarHead + (chef || scenario == "wrong-host" ? "" : "-- HD2-R29-MDL3-Host: dev.57 v1\n")
            + routeSlot + "\n" + (scenario == "duplicate-slots" ? routeSlot + "\n" : "") + "return {}\n";
        WritePatch(template.SourcePath, [
            (Lua, Phys, Script(chef || scenario == "wrong-physical" ? "-- HD2-Addon: mods/hd2modmanager/physbone\nreturn {}\n" : phys)),
            (Lua, Avatar, Script(source)),
            (Lua, 0xc74006e976b679a4, Script(chef || scenario == "wrong-vrd" ? "-- HD2-Addon: mods/hd2modmanager/physbone_vrd_r18\nreturn {}\n" : vrd)),
            (Lua, 0x8cbef2a78d16aa28, Script(config + "avatar v1\n")),
            (Lua, 0x8148d8f52d4ff658, Script(config + "physics v1\n")),
            (Lua, 0xa2673837423ae1c8, Script(config + "rules v1\nreturn {}\n")),
            (Lua, 0xb2617acc15e40cba, Script(config + "legacy v1\nreturn {}\n")),
            (Lua, 0x7b944f343106e288, Script(config + "catalog v1\nreturn {}\n"))]);
        var plan = Plan([template]);
        if (scenario == "competing-patch")
        {
            var partial = Map(B, 43, "existing-physics");
            WritePatch(partial.SourcePath, [(Lua, Phys, Script("return {}\n"))]);
            plan = Plan([template, partial]);
        }
        var fields = NativeFirstArmorDeployment.FormatCatalogFields("model/key", "管理器新名'\\\n1", "旧名", "模组名", [1, 2]);
        var route = "{version=1," + fields + "avatar={}}";
        var cache = Path.Combine(root, "cache");
        if (!accepted)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => R27PhysicsDeployment.PrepareAsync(plan, cache, default, nativeFirst: route).AsTask());
            Assert.False(Directory.Exists(cache));
            return;
        }
        var result = await R27PhysicsDeployment.PrepareAsync(plan, cache, default, nativeFirst: route);
        var mapping = Assert.Single(result.PatchMappings);
        Assert.Equal(template.TargetPath, mapping.TargetPath);
        Assert.Equal(source, await SourceForAsync(template.SourcePath, Avatar));
        Assert.Equal(source.Replace(routeSlot, "local route = " + route + " -- HD2-NATIVE-FIRST-V1", StringComparison.Ordinal),
            await SourceForAsync(mapping.SourcePath, Avatar));
        Assert.Equal(await SourceForAsync(template.SourcePath, Phys), await SourceForAsync(mapping.SourcePath, Phys));
        Assert.Equal(await SourceForAsync(template.SourcePath, 0xc74006e976b679a4), await SourceForAsync(mapping.SourcePath, 0xc74006e976b679a4));
    }

    [Fact]
    public void CatalogNameUsesManagerRevisionButKeySurvivesRename()
    {
        static string Name(string fields) => fields.Split("displayName='")[1].Split("',bodyMasks=")[0];
        static string Decode(string fields) => Encoding.UTF8.GetString(Name(fields).Split('\\', StringSplitOptions.RemoveEmptyEntries)
            .Select(number => byte.Parse(number, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
        var before = NativeFirstArmorDeployment.FormatCatalogFields("model/key", "显示名 🎮'\\\n1", "拥有者", "后备", [3]);
        var after = NativeFirstArmorDeployment.FormatCatalogFields("model/key", "重命名", "拥有者", "后备", [3]);
        Assert.Equal(before.Split(',')[0], after.Split(',')[0]);
        Assert.Equal("显示名 🎮'\\ 1", Decode(before));
        Assert.Equal("重命名", Decode(after));
        Assert.EndsWith(",bodyMasks={3},", before, StringComparison.Ordinal);
        Assert.Equal("拥有者", Decode(NativeFirstArmorDeployment.FormatCatalogFields("k", " ", "拥有者", "后备", [2])));
        Assert.Equal("后备", Decode(NativeFirstArmorDeployment.FormatCatalogFields("k", null, null, "后备", [1])));
        var bounded = NativeFirstArmorDeployment.FormatCatalogFields("k", string.Concat(Enumerable.Repeat("🎮", 240)), null, "后备", [1]);
        Assert.Equal(768, Encoding.UTF8.GetByteCount(Decode(bounded)));
    }

    private DeploymentPatchMapping Template(bool registered = false)
    {
        var m = Map(A, 42, "template");
        const string prefix = "-- HD2-R18-Config: ";
        var registeredHash = Convert.ToHexString(SHA256.HashData(new byte[160]));
        WritePatch(m.SourcePath, [
            (Lua, Phys, Script("-- HD2-Addon: mods/hd2modmanager/physbone\n" + Slot + "\nreturn {}")),
            (Lua, Avatar, Script("-- HD2-Addon: mods/hd2modmanager/armor_animation_route_r18\n" + Slot + "\nreturn {}")),
            (Lua, 0xc74006e976b679a4, Script("-- HD2-Addon: mods/hd2modmanager/physbone_vrd_r18\nreturn {}")),
            (Lua, 0x8cbef2a78d16aa28, Script(prefix + "avatar v1\nP|test|machine|0000000000000011|2|0123456789abcdef,0000000000000022\n")),
            (Lua, 0x8148d8f52d4ff658, Script(prefix + "physics v1\n" + (registered ? $"L|0123456789abcdef|independent_model|test|200||{registeredHash}\n" : ""))),
            (Lua, 0xa2673837423ae1c8, Script(prefix + "rules v1\nreturn {}")),
            (Lua, 0xb2617acc15e40cba, Script(prefix + "legacy v1\nreturn {}")),
            (Lua, 0x7b944f343106e288, Script(prefix + "catalog v1\nreturn {}"))]);
        return m;
    }

    private DeploymentPatchMapping[] Model(string archive, int number, bool hasRig, bool corrupt = false, bool duplicate = false, bool changedToc = false)
    {
        var m = Map(archive, number, archive + "-" + number);
        (ulong, ulong, byte[]) row = (Unit, 0x0123456789abcdef, new byte[160]);
        if (changedToc) row.Item3[^1] = 1; // Same TOC size and unchanged scene graph fields.
        WritePatch(m.SourcePath, duplicate ? [row, row] : [row]);
        if (!hasRig) return [m];
        var gpu = m with { SidecarKind = PatchSidecarKind.GpuResources, SourcePath = m.SourcePath + ".gpu_resources", TargetPath = m.TargetPath + ".gpu_resources" };
        var rig = new byte[32];
        "HD2SRG01"u8.CopyTo(rig);
        rig[8] = 2;
        var name = "hd2_spring_rig.bin"u8;
        var payload = 104 + name.Length;
        var container = new byte[payload + rig.Length + 56];
        "HD2PBX01"u8.CopyTo(container);
        W32(container, 8, 1); W64(container, 16, (ulong)container.Length); W64(container, 24, 48); W64(container, 32, (ulong)(56 + name.Length)); W32(container, 40, 1);
        W32(container, 48, (uint)name.Length); W64(container, 52, (ulong)payload); W64(container, 60, (ulong)rig.Length);
        SHA256.HashData(rig).CopyTo(container, 68); name.CopyTo(container.AsSpan(104)); rig.CopyTo(container, payload);
        "HD2PBFT1"u8.CopyTo(container.AsSpan(container.Length - 56)); W32(container, container.Length - 48, 1); W64(container, container.Length - 40, (ulong)container.Length);
        SHA256.HashData(container).CopyTo(container, container.Length - 32);
        if (corrupt) container[^1] ^= 1;
        File.WriteAllBytes(gpu.SourcePath, container);
        return [m, gpu];
    }

    [Fact]
    public async Task Mdl3CompatibleHostWithDifferentSourceUsesTheProtocolNotAContentHash()
    {
        var map = Mdl3Template();
        var original = await File.ReadAllBytesAsync(map.SourcePath);
        const string route = "{version=2,avatar={},models={}}";
        const string data = "{version=1,source={},loadouts={},stock={},overridden={},rigs={}}";
        Assert.True(await R29Mdl3Companion.IsTemplateAsync(map.SourcePath));
        Assert.True(await R27PhysicsDeployment.UsesMdl3DataAsync(Plan([map]), default));
        var prepared = await R27PhysicsDeployment.PrepareAsync(Plan([map]), Path.Combine(root, "prepared"), default,
            nativeFirst: route, mdl3Data: data);
        var bound = Assert.Single(prepared.PatchMappings);
        Assert.NotEqual(map.SourcePath, bound.SourcePath);
        Assert.Equal(map.TargetPath, bound.TargetPath);
        Assert.Equal(bound.SourcePath, Assert.Single(prepared.Operations).SourcePath);
        var host = await SourceForAsync(bound.SourcePath, Avatar);
        Assert.Contains("local route = " + route + " -- HD2-NATIVE-FIRST-V1\n", host);
        Assert.Contains("-- synthetic changed host body, still the same protocol\n", host);
        Assert.Contains("local deployment = " + data + " -- HD2-R29.3-DATA-V1\n", host);
        Assert.False(await R29Mdl3Companion.IsTemplateAsync(bound.SourcePath));
        foreach (var id in (await new PatchTocScanner().ScanEntriesAsync(map.SourcePath)).Select(row => row.AssetKey.FileId).Where(id => id != Avatar))
            Assert.Equal(await SourceForAsync(map.SourcePath, id), await SourceForAsync(bound.SourcePath, id));
        Assert.Equal(original, await File.ReadAllBytesAsync(map.SourcePath));
        Assert.False(Directory.Exists(Path.Combine(root, "data")));
    }

    [Fact]
    public async Task Mdl3RejectsDuplicateDataSlotsWithoutPreparingAPatch()
    {
        var map = Mdl3Template(extraHostSource: "local deployment = nil -- HD2-R29.3-DATA-V1\n");
        var output = Path.Combine(root, "prepared");
        await Assert.ThrowsAsync<InvalidDataException>(() => R27PhysicsDeployment.PrepareAsync(Plan([map]), output, default,
            nativeFirst: "{version=2}", mdl3Data: "{version=1}").AsTask());
        Assert.False(Directory.Exists(output));
    }

    private DeploymentPatchMapping Mdl3Template(string? physical = null, string? extraHostSource = null)
    {
        var map = Map(A, 2, "mdl3");
        const string configs = "-- HD2-R18-Config: ";
        WritePatch(map.SourcePath,
        [
            (Lua, Phys, Script(physical ?? "-- HD2-R29-MDL3-Hosted: physbone v1\nreturn nil\n")),
            (Lua, 0xc74006e976b679a4, Script("-- HD2-R29-MDL3-Hosted: vrd-control v1\nreturn nil\n")),
            (Lua, Avatar, Script("-- HD2-Addon: mods/hd2modmanager/armor_animation_route_r18\n"
                + "-- HD2-R29-MDL3-Host: dev.57 v1\nlocal route = nil -- HD2-NATIVE-FIRST-V1\n"
                + "local deployment = nil -- HD2-R29.3-DATA-V1\n"
                + "-- synthetic changed host body, still the same protocol\n" + (extraHostSource ?? string.Empty))),
            (Lua, 0x8cbef2a78d16aa28, Script(configs + "avatar v1\n")),
            (Lua, 0x8148d8f52d4ff658, Script(configs + "physics v1\n")),
            (Lua, 0xa2673837423ae1c8, Script(configs + "rules v1\n")),
            (Lua, 0xb2617acc15e40cba, Script(configs + "legacy v1\n")),
            (Lua, 0x7b944f343106e288, Script(configs + "catalog v1\n")),
        ]);
        return map;
    }

    private DeploymentPatchMapping Map(string archive, int index, string folder)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, folder)).FullName;
        return new(null, Path.Combine(directory, archive + ".patch_0"), Path.Combine(root, "data", archive + ".patch_" + index), archive, 0, index, PatchSidecarKind.Base);
    }

    private ApplyPlan Plan(IReadOnlyList<DeploymentPatchMapping> mappings) => new(Path.Combine(root, "data"), mappings.Select(m => new ApplyOperation(ApplyOperationKind.DeployPatch, m.TargetPath, m.SourcePath, m.ArchiveHex16, 0, m.TargetPatchIndex, m.SidecarKind, null)).ToArray()) { PatchMappings = mappings };


    private static byte[] Script(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text); var buf = new byte[8 + bytes.Length];
        W32(buf, 0, (uint)bytes.Length); W32(buf, 4, 2); bytes.CopyTo(buf, 8); return buf;
    }

    private static async Task<string> SourceForAsync(string path, ulong id)
    {
        var e = (await new PatchTocScanner().ScanEntriesAsync(path)).Single(e => e.AssetKey.FileId == id);
        var raw = await File.ReadAllBytesAsync(path);
        return Encoding.UTF8.GetString(raw, checked((int)e.TocDataOffset + 8), checked((int)e.TocDataSize - 8));
    }

    private static void WritePatch(string path, (ulong Type, ulong Id, byte[] Data)[] rows)
    {
        rows = rows.OrderBy(r => r.Type).ThenBy(r => r.Id).ToArray();
        var kinds = rows.GroupBy(r => r.Type).ToArray();
        var begin = 72 + 32 * kinds.Length; var payload = begin + 80 * rows.Length;
        var raw = new byte[payload + rows.Sum(r => r.Data.Length)];
        W32(raw, 0, 0xf0000011); W32(raw, 4, (uint)kinds.Length); W32(raw, 8, (uint)rows.Length);
        for (var i = 0; i < kinds.Length; i++) { W64(raw, 72 + 32 * i + 8, kinds[i].Key); W64(raw, 72 + 32 * i + 16, (ulong)kinds[i].Count()); }
        for (var i = 0; i < rows.Length; i++)
        {
            var r = rows[i]; var offset = begin + 80 * i;
            W64(raw, offset, r.Id); W64(raw, offset + 8, r.Type); W64(raw, offset + 16, (ulong)payload);
            W32(raw, offset + 56, (uint)r.Data.Length); W32(raw, offset + 76, (uint)(i + 1));
            r.Data.CopyTo(raw, payload); payload += r.Data.Length;
        }
        File.WriteAllBytes(path, raw);
    }

    private static void W32(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    private static void W64(byte[] bytes, int offset, ulong value) => BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(offset), value);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
}