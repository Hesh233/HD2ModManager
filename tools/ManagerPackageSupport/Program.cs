using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

try
{
if (args.Length < 2) throw new ArgumentException("Usage: ManagerPackageSupport audit <install> <report> | physics-check <install> | physics <install> <new-output-dir>");
var root = Path.GetFullPath(args[1]);
var options = new JsonSerializerOptions { WriteIndented = true };
if (args[0] == "audit" && args.Length == 3)
{
    var core = Inspect(Path.Combine(root, "HD2ModCore.dll"));
    var gui = Inspect(Path.Combine(root, "HD2ModManager.dll"));
    File.WriteAllText(args[2], JsonSerializer.Serialize(new { scope = "Offline PE metadata/IL/resources only; no managed assembly execution", core, gui }, options));
    Console.WriteLine("Static PE/IL/resource audit written.");
    return;
}
if (args[0] is not ("physics" or "physics-check")) throw new ArgumentException("Unknown command");
if (args[0] == "physics" && args.Length != 3) throw new ArgumentException("physics requires a new output directory");
var inputNames = new[] { "HD2ModCore.dll", "HD2GameItemAssets.dll" };
var inputs = inputNames.ToDictionary(n => n, n => Hash(File.ReadAllBytes(Path.Combine(root, n))));
var context = new AssemblyLoadContext("installed-production-physics", isCollectible: true);
context.Resolving += (ctx, name) => {
    var path = Path.Combine(root, Path.GetFileName(name.Name) + ".dll");
    return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
};
var assembly = context.LoadFromAssemblyPath(Path.Combine(root, "HD2ModCore.dll"));
var catalog = assembly.GetType("HD2ModCore.Infrastructure.LuaAddonCatalog", true)!;
var feature = catalog.GetMethod("Physics", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
string Value(string key) => (string)feature.GetType().GetProperty(key)!.GetValue(feature)!;
var rawSource = Value("Source");
var source = rawSource.Replace("\r\n", "\n", StringComparison.Ordinal);
// The actual scanner caps TOC size, not compressed ZIP length or character count.
if (Encoding.UTF8.GetByteCount(rawSource) > 4 * 1024 * 1024 - 8)
    throw new InvalidDataException("Physics Lua resource exceeds Chef 4 MiB loading limit (including 8-byte envelope)");
var owner = Value("AddonId");
var guid = Value("ModGuid");
if (owner != "mods/hd2modmanager/physbone" || guid != "7c1e2b90-5f3a-4d68-9a11-2b7c4e5f6a01") throw new InvalidDataException("Not the production physics feature");
if (!source.StartsWith("-- HD2-Addon: " + owner + "\n", StringComparison.Ordinal)) throw new InvalidDataException("Invalid production owner/BOM");
string Version(string method) {
    var text = (string)assembly.GetType("HD2ModCore.Infrastructure.PhysBoneLuaSource", true)!.GetMethod(method)!.Invoke(null, null)!;
    var match = Regex.Match(text, @"(?i)\bversion\s*=\s*['""]([^'""\s]+)['""]");
    if (!match.Success) throw new InvalidDataException("Missing version: " + method);
    var version = match.Groups[1].Value;
    if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$")) throw new InvalidDataException("Test/preview physics version refused: " + version);
    return version;
}
var runtimeVersion = Version("LoadRuntime");
var compatVersion = Version("LoadCompat");
if (args[0] == "physics-check") {
    foreach (var pair in inputs) if (Hash(File.ReadAllBytes(Path.Combine(root, pair.Key))) != pair.Value) throw new IOException("Installed input changed");
    Console.WriteLine(JsonSerializer.Serialize(new { owner, guid, runtimeVersion, compatVersion, sourceSha256 = Hash(Encoding.UTF8.GetBytes(source)), inputs }, options));
    return;
}
var output = Path.GetFullPath(args[2]);
if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Output must not exist");
Directory.CreateDirectory(output);
var export = Path.Combine(output, "export");
assembly.GetType("HD2ModCore.Infrastructure.PhysBoneLuaPackageExport", true)!.GetMethod("Export")!.Invoke(null, [export]);
var patch = "9ba626afa44a3aa3.patch_0";
var names = new[] { "manifest.json", patch, patch + ".stream", patch + ".gpu_resources" };
using (var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(export, "manifest.json")))) {
    if (manifest.RootElement.GetProperty("Guid").GetString() != guid || manifest.RootElement.GetProperty("Name").GetString() != Value("Title")) throw new InvalidDataException("Production manifest mismatch");
}
var bytes = File.ReadAllBytes(Path.Combine(export, patch));
if (bytes.Length < 200 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != 0xf0000011
    || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)) != 1 || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(8)) != 1
    || BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(112)) != 0xa14e8dfa2cd117e2) throw new InvalidDataException("Invalid one-resource Lua patch");
var hashType = context.LoadFromAssemblyPath(Path.Combine(root, "HD2GameItemAssets.dll")).GetType("HD2GameItemAssets.StingrayHash", true)!;
var resourceId = (ulong)hashType.GetMethod("Murmur64A", [typeof(string)])!.Invoke(null, [owner])!;
if (BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(104)) != resourceId) throw new InvalidDataException("Lua resource owner hash mismatch");
var offset = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(120)));
var size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(160)));
if (offset < 184 || size < 8 || offset > bytes.Length - size || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4)) != 2
    || BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)) != size - 8) throw new InvalidDataException("Invalid Lua resource payload");
var body = Encoding.UTF8.GetString(bytes, offset + 8, size - 8).Replace("\r\n", "\n", StringComparison.Ordinal);
if (body != source) throw new InvalidDataException("Exported patch differs from installed production source");
foreach (var name in names.Skip(2)) if (new FileInfo(Path.Combine(export, name)).Length != 0) throw new InvalidDataException("Unexpected external patch data");
var zipPath = Path.Combine(output, "physics-runtime.zip");
using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create)) foreach (var name in names) zip.CreateEntryFromFile(Path.Combine(export, name), name, CompressionLevel.Optimal);
using (var zip = ZipFile.OpenRead(zipPath)) {
    if (zip.Entries.Count != names.Length) throw new InvalidDataException("Physics ZIP entry count mismatch");
    foreach (var name in names) {
        using var stream = zip.GetEntry(name)!.Open();
        using var memory = new MemoryStream(); stream.CopyTo(memory);
        if (!memory.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(export, name)))) throw new InvalidDataException("Physics ZIP readback mismatch");
    }
}
foreach (var pair in inputs) if (Hash(File.ReadAllBytes(Path.Combine(root, pair.Key))) != pair.Value) throw new IOException("Installed input changed while exporting");
var report = new { kind = "production-physics-runtime", owner, guid, runtimeVersion, compatVersion, inputs,
    producer = "Installed HD2ModCore.PhysBoneLuaPackageExport.Export (no source rebuild, no test ZIP reuse)",
    sourceSha256 = Hash(Encoding.UTF8.GetBytes(source)), zipSha256 = Hash(File.ReadAllBytes(zipPath)),
    entries = names.Select(n => new { path = n, bytes = new FileInfo(Path.Combine(export, n)).Length, sha256 = Hash(File.ReadAllBytes(Path.Combine(export, n))) }).ToArray() };
File.WriteAllText(Path.Combine(output, "physics-provenance.json"), JsonSerializer.Serialize(report, options));
Console.WriteLine(JsonSerializer.Serialize(report, options));

}
catch (Exception error)
{
    Console.Error.WriteLine(error.GetBaseException().Message);
    Environment.ExitCode = 1;
}

static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
static object Inspect(string path) {
    using var pe = new PEReader(File.OpenRead(path)); var r = pe.GetMetadataReader();
    var resources = new List<object>();
    foreach (var h in r.ManifestResources) {
        var resource = r.GetManifestResource(h); if (!resource.Implementation.IsNil) continue;
        var section = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress);
        var reader = section.GetReader(checked((int)resource.Offset), section.Length - checked((int)resource.Offset));
        var data = reader.ReadBytes(reader.ReadInt32()); var text = Encoding.UTF8.GetString(data);
        resources.Add(new { name = r.GetString(resource.Name), bytes = data.Length, sha256 = Hash(data),
            versions = Regex.Matches(text, @"(?i)\bversion\s*=\s*['""]([^'""\s]+)['""]").Select(m => m.Groups[1].Value).Distinct().ToArray(),
            hasB3OptionModule = text.Contains("INSERT OPTION SWITCH MODULE", StringComparison.Ordinal) || text.Contains("local OptionSwitches=", StringComparison.Ordinal),
            hasFirstPersonSourceModule = text.Contains("INSERT FIRST PERSON SOURCE MODULE", StringComparison.Ordinal) || text.Contains("FirstPersonSource.new", StringComparison.Ordinal) });
    }
    var methods = new List<object>();
    foreach (var h in r.MethodDefinitions) {
        var m = r.GetMethodDefinition(h); var owner = TypeName(r, m.GetDeclaringType()); var name = r.GetString(m.Name);
        if (!(owner.Contains("NativeSkeletonProjectService", StringComparison.Ordinal)
            || owner.Contains("ImportVpkSourceAsync", StringComparison.Ordinal)) || m.RelativeVirtualAddress == 0) continue;
        var il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes()!;
        var strings = new List<string>(); var calls = new List<string>();
        var ops = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static).Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => unchecked((ushort)o.Value));
        for (var at = 0; at < il.Length;) {
            ushort value = il[at++]; if (value == 0xfe) value = (ushort)(0xfe00 | il[at++]); var op = ops[value];
            if (op.OperandType == OperandType.InlineString) strings.Add(r.GetUserString(MetadataTokens.UserStringHandle(BitConverter.ToInt32(il, at) & 0xffffff)));
            if (op.OperandType == OperandType.InlineMethod) calls.Add(EntityName(r, MetadataTokens.EntityHandle(BitConverter.ToInt32(il, at))));
            at += op.OperandType switch {
                OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, at),
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2, OperandType.InlineI8 or OperandType.InlineR => 8, _ => 4 };
        }
        methods.Add(new { type = owner, name, ilSha256 = Hash(il), strings = strings.Distinct().ToArray(), calls = calls.Distinct().ToArray() });
    }
    return new { path = Path.GetFullPath(path), sha256 = Hash(File.ReadAllBytes(path)), resources, methods };
}
static string TypeName(MetadataReader r, TypeDefinitionHandle h) {
    var t = r.GetTypeDefinition(h); return (t.GetDeclaringType().IsNil ? r.GetString(t.Namespace) : TypeName(r, t.GetDeclaringType())) + "." + r.GetString(t.Name);
}
static string EntityName(MetadataReader r, EntityHandle h) => h.Kind switch {
    HandleKind.MethodDefinition => TypeName(r, r.GetMethodDefinition((MethodDefinitionHandle)h).GetDeclaringType()) + "::" + r.GetString(r.GetMethodDefinition((MethodDefinitionHandle)h).Name),
    HandleKind.MemberReference => EntityName(r, r.GetMemberReference((MemberReferenceHandle)h).Parent) + "::" + r.GetString(r.GetMemberReference((MemberReferenceHandle)h).Name),
    HandleKind.TypeReference => r.GetString(r.GetTypeReference((TypeReferenceHandle)h).Namespace) + "." + r.GetString(r.GetTypeReference((TypeReferenceHandle)h).Name),
    HandleKind.TypeDefinition => TypeName(r, (TypeDefinitionHandle)h),
    HandleKind.MethodSpecification => EntityName(r, r.GetMethodSpecification((MethodSpecificationHandle)h).Method), _ => h.Kind.ToString() };
