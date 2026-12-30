using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

using static SkinCensorSync.ModelFile;

namespace SkinCensorSync;

/// <summary>
/// Latex for a face. The shader of clothes takes its color from a table that the game only has for clothes, so a face is black with it.
/// The one for skin has its color in a setting instead, and the same light and shine. Everything else of the material is that of the
/// game's own skin, which is read from the game and is not in here.
/// </summary>
public static class FaceLatex
{
    /// <summary>The plainest skin there is.</summary>
    public const string Plain = "chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_a.mtrl";

    public const string Normal = "chara/human/c0201/obj/face/censorlayer_even.tex";
    public const string White = "chara/human/c0201/obj/face/censorlayer_white.tex";

    /// <summary>An even surface. Blue is how much of your skin color is in it, which is nothing.</summary>
    public const uint Even = 0xFF808000;

    private const string Shader = "skin.shpk";
    private const uint DiffuseColor = 0x2C2A34DD;
    private const uint Diffuse = 0x115306BE, NormalMap = 0x0C5EC1F1, Mask = 0x8A4E82B6;

    /// <summary>Where the texture with the shine goes. It has the name of the signal in it, so it is new each time too.</summary>
    public static string ShineOf(string signal) => signal[..^4] + "_shine.tex";

    /// <summary>Red is how strong the light on it is, green how rough it is, and blue that no light goes through it.</summary>
    public static uint Shine(float shine) => 0xFFFF00FF | ((uint)MathF.Round(255 * CensorMaterial.RoughOf(shine)) << 8);

    /// <param name="plain">The file of <see cref="Plain"/>.</param>
    /// <param name="signal">The one of <see cref="CensorMaterial.NewSignal"/> for this time.</param>
    /// <exception cref="InvalidDataException">The game writes it in another way now.</exception>
    public static byte[] Make(byte[] plain, CensorStyle style, string signal)
    {
        try
        {
            return Change(plain, style, signal);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            throw new InvalidDataException("the material of skin is not known");
        }
    }

    private static byte[] Change(byte[] plain, CensorStyle style, string signal)
    {
        var (tableSize, namesSize, shaderName) = (Get<ushort>(plain, 6), Get<ushort>(plain, 8), Get<ushort>(plain, 10));
        var (textures, sets, aboutSize) = ((int)plain[12], plain[13] + plain[14], (int)plain[15]);
        var namesAt = 16 + (4 * (textures + sets));
        var names = Enumerable.Range(0, textures + sets).Select(i => NameAt(Get<ushort>(plain, 16 + (4 * i)))).Append(NameAt(shaderName)).ToArray();
        var flags = Enumerable.Range(0, textures + sets).Select(i => Get<ushort>(plain, 18 + (4 * i))).ToArray();
        var between = plain[(namesAt + namesSize)..(namesAt + namesSize + aboutSize + tableSize)];

        var at = namesAt + namesSize + between.Length;
        var (valuesSize, keys, count, samplers) = (Get<ushort>(plain, at), Get<ushort>(plain, at + 2), Get<ushort>(plain, at + 4), Get<ushort>(plain, at + 6));
        var constantsAt = at + 12 + (8 * keys);
        var samplersAt = constantsAt + (8 * count);
        var valuesAt = samplersAt + (12 * samplers);
        if (names[^1] != Shader || valuesAt + valuesSize != plain.Length)
            throw new InvalidDataException("the material of skin is not known");

        foreach (var (sampler, texture) in ((uint, string)[])[(Diffuse, White), (NormalMap, Normal), (Mask, ShineOf(signal))])
        {
            var found = Enumerable.Range(0, samplers).Select(i => samplersAt + (12 * i)).Where(s => Get<uint>(plain, s) == sampler).ToArray();
            if (found.Length != 1 || Get<uint>(plain, found[0] + 8) is var number && number >= textures)
                throw new InvalidDataException("the material of skin is not known");
            (names[number], flags[number]) = (texture, (ushort)0);
        }

        var settings = new List<(uint Id, byte[] Values)>();
        for (var i = 0; i < count; i++)
        {
            var one = constantsAt + (8 * i);
            var from = valuesAt + Get<ushort>(plain, one + 4);
            settings.Add((Get<uint>(plain, one), plain[from..(from + Get<ushort>(plain, one + 6))]));
        }

        // The shader takes it times itself.
        settings.RemoveAll(s => s.Id == DiffuseColor);
        settings.Add((DiffuseColor, [.. CensorMaterial.LightOf(style.Color).SelectMany(c => BitConverter.GetBytes(MathF.Sqrt(c)))]));

        var text = Encoding.UTF8.GetBytes(string.Concat(names.Select(n => n + "\0")));
        Array.Resize(ref text, (text.Length + 3) / 4 * 4);
        var starts = names.Select((_, i) => names.Take(i).Sum(n => Encoding.UTF8.GetByteCount(n) + 1)).ToArray();

        var file = new MemoryStream();
        var to = new BinaryWriter(file);
        to.Write(plain.AsSpan(0, 8));
        to.Write((ushort)text.Length);
        to.Write((ushort)starts[^1]);
        to.Write(plain.AsSpan(12, 4));
        for (var i = 0; i < flags.Length; i++)
        {
            to.Write((ushort)starts[i]);
            to.Write(flags[i]);
        }

        to.Write(text);
        to.Write(between);
        to.Write((ushort)settings.Sum(s => s.Values.Length));
        to.Write(keys);
        to.Write((ushort)settings.Count);
        to.Write(plain.AsSpan(at + 6, 6 + (8 * keys)));
        var place = 0;
        foreach (var (id, values) in settings)
        {
            to.Write(id);
            to.Write((ushort)place);
            to.Write((ushort)values.Length);
            place += values.Length;
        }

        to.Write(plain.AsSpan(samplersAt, 12 * samplers));
        foreach (var (_, values) in settings)
            to.Write(values);
        file.Position = 4;
        to.Write((ushort)file.Length);
        return file.ToArray();

        string NameAt(int start) => Encoding.UTF8.GetString(plain, namesAt + start, Array.IndexOf(plain, (byte)0, namesAt + start) - namesAt - start);
    }
}
