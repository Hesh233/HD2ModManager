using System.Buffers.Binary;
using HD2ModCore.Infrastructure;
using Xunit;

namespace HD2ModCore.Tests;

public sealed class R294AnimatorLayoutTests
{
    [Theory]
    [InlineData("valid", true)]
    [InlineData("layout", false)]
    [InlineData("foreign", false)]
    [InlineData("inconsistent", false)]
    [InlineData("collapsed", false)]
    [InlineData("overlap", false)]
    public void OnlyTheDeclaredAnimationReferencesMayChange(string change, bool expected)
    {
        var slots = new[] {8, 16, 32};
        var original = new byte[48];
        original[28] = 91; // structural byte, not an animation reference
        Write(original, 8, 10); Write(original, 16, 11); Write(original, 32, 10);
        var independent = (byte[])original.Clone();
        Write(independent, 8, 20); Write(independent, 16, 21); Write(independent, 32, 20);
        switch (change)
        {
            case "layout": independent[28] = 115; break;
            case "foreign": Write(independent, 16, 42); break;
            case "inconsistent": Write(independent, 32, 21); break;
            case "collapsed": Write(independent, 16, 20); break;
            case "overlap": slots[1] = 9; break;
        }
        Assert.Equal(expected, R294AnimatorLayout.OnlyRekey(original, independent, slots, new HashSet<ulong> {20, 21}));
    }

    private static void Write(byte[] data, int offset, ulong value)
        => BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), value);
}
