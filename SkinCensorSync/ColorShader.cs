using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;

namespace SkinCensorSync;

/// <summary>
/// The changed glass shader can only draw black. This makes a copy of it, on your own computer, that takes the color from the
/// material instead. Materials that do not say one stay black, so the clothes censor looks the same with it.
/// </summary>
public static class ColorShader
{
    /// <summary>Red, green, blue and the opacity: settings of the glass that nothing in this way of drawing uses, and that are 0, 0, 0, 1.</summary>
    public static readonly uint[] Settings = [0x6421DD30, 0x4048A102, 0x6BE878E0, 0x43345395];

    /// <summary>Where those are among the settings, in groups of four numbers.</summary>
    private const uint Place = 19;

    private const uint Nothing = 0x0100003A;

    // "The result is 0, 0, 0, 1" and "the result is the settings in that place", which is shorter and gets filled up.
    private static readonly byte[] Black = Bytes(0x08000036, 0x001020F2, 0, 0x00004002, 0, 0, 0, 0x3F800000);
    private static readonly byte[] Colored = Bytes(0x06000036, 0x001020F2, 0, 0x00208E46, 0, Place, Nothing, Nothing);

    /// <summary>"There are settings", before how many groups of four of them are used.</summary>
    private static readonly byte[] Declared = Bytes(0x04000059, 0x00208E46, 0);

    /// <exception cref="InvalidDataException">It is another version, that this does not know.</exception>
    public static byte[] Make(byte[] shader)
    {
        for (var i = 0; i < Settings.Length; i++)
        {
            // Its list of settings has the place of each one and its size, in bytes.
            if (shader.AsSpan().IndexOf(Bytes(Settings[i], (4u << 16) | ((16 * Place) + (4 * (uint)i)))) < 0)
                throw NotKnown();
        }

        var made = (byte[])shader.Clone();
        var count = 0;
        for (var from = 0; Next(made, "DXBC"u8, from) is var start and >= 0; count++)
        {
            var size = start + 32 <= made.Length ? BinaryPrimitives.ReadInt32LittleEndian(made.AsSpan(start + 24)) : 0;
            if (size < 32 || start + size > made.Length)
                throw NotKnown();

            from = start + size;
            var program = made.AsSpan(start, size);
            var black = program.IndexOf(Black);
            if (black < 0)
            {
                count--;
                continue;
            }

            var declared = program.IndexOf(Declared);
            if (declared < 0 || declared > black || program[(black + Black.Length)..].IndexOf(Black) >= 0 || !Checksum(program).AsSpan().SequenceEqual(program[4..20]))
                throw NotKnown();

            Colored.CopyTo(program[black..]);
            var used = program.Slice(declared + Declared.Length, 4);
            BinaryPrimitives.WriteUInt32LittleEndian(used, Math.Max(BinaryPrimitives.ReadUInt32LittleEndian(used), Place + 1));
            // Windows does not take a program whose checksum is wrong.
            Checksum(program).CopyTo(program[4..]);
        }

        return count > 0 ? made : throw NotKnown();
    }

    private static InvalidDataException NotKnown() => new("this version of the glass shader cannot have a color");

    private static int Next(byte[] data, ReadOnlySpan<byte> what, int from) => data.AsSpan(from).IndexOf(what) is >= 0 and var found ? from + found : -1;

    private static byte[] Bytes(params uint[] numbers) => MemoryMarshal.AsBytes(numbers.AsSpan()).ToArray();

    /// <summary>The checksum of a compiled shader: MD5 with an ending of its own, over everything behind the checksum.</summary>
    public static byte[] Checksum(ReadOnlySpan<byte> program)
    {
        var data = program[20..];
        uint[] state = [0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476];
        var whole = data.Length / 64 * 64;
        for (var i = 0; i < whole; i += 64)
            Mix(state, data.Slice(i, 64));

        var rest = data[whole..];
        Span<byte> last = stackalloc byte[128];
        last.Clear();
        var (first, second) = ((uint)data.Length * 8, ((uint)data.Length * 2) | 1);
        if (rest.Length >= 56)
        {
            rest.CopyTo(last);
            last[rest.Length] = 0x80;
            BinaryPrimitives.WriteUInt32LittleEndian(last[64..], first);
            BinaryPrimitives.WriteUInt32LittleEndian(last[124..], second);
            Mix(state, last[..64]);
            Mix(state, last[64..]);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(last, first);
            rest.CopyTo(last[4..]);
            last[4 + rest.Length] = 0x80;
            BinaryPrimitives.WriteUInt32LittleEndian(last[60..], second);
            Mix(state, last[..64]);
        }

        return Bytes(state);
    }

    private static void Mix(uint[] state, ReadOnlySpan<byte> block)
    {
        ReadOnlySpan<int> turns = [7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21];
        var words = MemoryMarshal.Cast<byte, uint>(block);
        var (a, b, c, d) = (state[0], state[1], state[2], state[3]);
        for (var i = 0; i < 64; i++)
        {
            var (mixed, word) = (i / 16) switch
            {
                0 => ((b & c) | (~b & d), i),
                1 => ((d & b) | (~d & c), ((5 * i) + 1) % 16),
                2 => (b ^ c ^ d, ((3 * i) + 5) % 16),
                _ => (c ^ (b | ~d), 7 * i % 16)
            };
            var sum = a + mixed + (uint)(long)(Math.Abs(Math.Sin(i + 1)) * 4294967296.0) + words[word];
            (a, d, c, b) = (d, c, b, b + BitOperations.RotateLeft(sum, turns[(i / 16 * 4) + (i % 4)]));
        }

        (state[0], state[1], state[2], state[3]) = (state[0] + a, state[1] + b, state[2] + c, state[3] + d);
    }
}
