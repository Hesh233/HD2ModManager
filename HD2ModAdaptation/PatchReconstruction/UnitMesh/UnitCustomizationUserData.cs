using System.Buffers.Binary;
using System.Text;

namespace HD2ModAdaptation.PatchReconstruction.UnitMesh;

/// <summary>The supported native customization string dictionary, not the SDK's loose four-string view.</summary>
internal static class UnitCustomizationUserData
{
    private const uint DictionaryType = 8;
    private const uint StringType = 3;
    private static readonly uint[] PropertyKeys = [0xe0a22d09, 0xccc35462, 0xcb065493, 0xa21bd0e0];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal sealed record Record(int Extent, byte[] RootHeader, UnitCustomizationInfo Values);

    internal static Record? Read(ReadOnlySpan<byte> data, int offset, int limit, List<string> diagnostics)
    {
        bool Fits(int cursor, int length) => cursor >= offset && length >= 0
            && cursor <= limit && length <= limit - cursor;
        if (offset < 0 || limit > data.Length || !Fits(offset, 12))
            return Fail("CustomizationInfo dictionary header is out of range.", diagnostics);
        var declared = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset, 4));
        if (declared > int.MaxValue - 4 || declared < 8 || !Fits(offset, (int)declared + 4))
            return Fail("CustomizationInfo dictionary payload length is invalid.", diagnostics);
        if (BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4)) != DictionaryType)
            return Fail("CustomizationInfo root is not a native dictionary (type 8).", diagnostics);
        var end = checked(offset + (int)declared + 4);
        var values = new string[4];
        var cursor = offset + 12;
        for (var index = 0; index < 4; index++)
        {
            if (!Fits(cursor, 16) || cursor > end - 16)
                return Fail("CustomizationInfo property header is truncated.", diagnostics);
            var key = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(cursor, 4));
            var next = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(cursor + 4, 4));
            var type = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(cursor + 8, 4));
            var rawLength = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(cursor + 12, 4));
            if (key != PropertyKeys[index] || type != StringType)
                return Fail($"CustomizationInfo property {index} has an unsupported key/type.", diagnostics);
            if (rawLength == 0 || rawLength > int.MaxValue || rawLength % 4 != 0
                || rawLength > end - cursor - 16)
                return Fail($"CustomizationInfo property {index} string length/alignment is invalid.", diagnostics);
            var bytes = data.Slice(cursor + 16, (int)rawLength);
            var nul = bytes.IndexOf((byte)0);
            if (nul < 0 || bytes[nul..].IndexOfAnyExcept((byte)0) >= 0)
                return Fail($"CustomizationInfo property {index} needs a NUL and zero string padding.", diagnostics);
            try { values[index] = Utf8.GetString(bytes[..nul]); }
            catch (DecoderFallbackException)
            { return Fail($"CustomizationInfo property {index} is not valid UTF-8.", diagnostics); }
            cursor = checked(cursor + 16 + (int)rawLength);
            // Native next links are relative to the root type word, four bytes after the length.
            var expected = index == 3 ? uint.MaxValue : checked((uint)(cursor - offset - 4));
            if (next != expected)
                return Fail($"CustomizationInfo property {index} next link is invalid.", diagnostics);
        }
        if (cursor != end)
            return Fail("CustomizationInfo dictionary length does not end after its four known properties.", diagnostics);
        var alignedEnd = checked((end + 15) & ~15);
        if (offset % 16 != 0 || !Fits(end, alignedEnd - end)
            || data.Slice(end, alignedEnd - end).IndexOfAnyExcept((byte)0) >= 0)
            return Fail("CustomizationInfo dictionary has unsupported alignment/padding; opaque data was not changed.", diagnostics);
        return new(alignedEnd - offset, data.Slice(offset, 12).ToArray(),
            new(values[0], values[1], values[2], values[3]));
    }

    internal static byte[]? Serialize(Record original, UnitCustomizationInfo customization, List<string> diagnostics)
    {
        var fields = new[] { customization.BodyType, customization.Slot, customization.Weight, customization.PieceType };
        if (fields.Any(value => value.Contains('\0')))
        {
            diagnostics.Add("CustomizationInfo replacement strings cannot contain embedded NULs.");
            return null;
        }
        byte[][] encoded;
        try { encoded = fields.Select(Utf8.GetBytes).ToArray(); }
        catch (EncoderFallbackException)
        {
            diagnostics.Add("CustomizationInfo replacement strings are not valid UTF-8.");
            return null;
        }
        var sizes = encoded.Select(bytes => checked((bytes.Length + 1 + 3) & ~3)).ToArray();
        var payloadSize = checked(12 + sizes.Sum(size => 16 + size));
        var data = new byte[checked((payloadSize + 15) & ~15)];
        original.RootHeader.CopyTo(data, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), checked((uint)(payloadSize - 4)));
        var cursor = 12;
        for (var index = 0; index < 4; index++)
        {
            var next = checked(cursor + 16 + sizes[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(cursor, 4), PropertyKeys[index]);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(cursor + 4, 4), index == 3 ? uint.MaxValue : checked((uint)(next - 4)));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(cursor + 8, 4), StringType);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(cursor + 12, 4), checked((uint)sizes[index]));
            encoded[index].CopyTo(data, cursor + 16);
            cursor = next;
        }
        return data;
    }

    private static Record? Fail(string message, List<string> diagnostics)
    {
        diagnostics.Add(message);
        return null;
    }
}
