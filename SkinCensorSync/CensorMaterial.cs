using System;
using System.IO;
using System.Linq;
using System.Text;

namespace SkinCensorSync;

/// <summary>What the layer looks like. Saved as a number: new ones at the end.</summary>
public enum CensorKind
{
    /// <summary>Blocks that keep their size on the body, in millimetres.</summary>
    Blocks3D,

    /// <summary>Blocks that keep their size on the screen, in pixels.</summary>
    Blocks,
    Blur3D,
    Blur,
    Color,

    /// <summary>No layer: the skin itself has another material, and a face becomes a mask.</summary>
    Latex
}

/// <param name="Size">In millimetres or pixels, see <see cref="CensorKind"/>.</param>
/// <param name="Distance">How far it is in front of the skin, in millimetres.</param>
/// <param name="Shine">For <see cref="CensorKind.Latex"/>, from 0 to 1.</param>
/// <param name="Face">Whether the face is covered too.</param>
/// <param name="Color">For <see cref="CensorKind.Color"/>, like 0xRRGGBB.</param>
/// <param name="Same">Whether the body has the latex of the face, so nobody sees where they meet. That one shines less.</param>
/// <param name="Parts">What of the body is covered. Latex covers all of it or nothing.</param>
/// <param name="StandIn">Whether new clothes have skin in one color until their layer is ready. Latex is on them at once anyway.</param>
public sealed record CensorStyle(CensorKind Kind, float Size, float Distance, int Color = 0, bool Face = false, float Shine = 0, bool Same = false, BodyParts Parts = BodyParts.All, bool StandIn = false)
{
    /// <summary>The glass shader can do black by itself. Other colors need <see cref="ColorShader"/>.</summary>
    public bool NeedsColor => Kind == CensorKind.Color && Color != 0;

    /// <summary>Whether this is something to cover at all.</summary>
    public bool Covers(WornModel model) => model.IsFace ? Face : Parts != BodyParts.None;
}

/// <summary>
/// Writes the material of the layer. It only has settings for the changed glass shader of the clothes censor, and empty
/// textures.
/// </summary>
public static class CensorMaterial
{
    public const string Shader = "shader/sm5/shpk/characterglass.shpk";

    /// <summary>How far the layer is pulled towards the camera, in millimetres. It stays in the same place on the screen.</summary>
    private const uint Pull = 0xB61D7498;

    /// <summary>The bone the blocks are lined up from, by its place in the list of the mesh.</summary>
    private const uint Bone = 0xAD94E254;

    private const uint Mode = 0xAE4F649C;
    private const uint Size = 0x7801E004;
    private const string Texture = "chara/common/texture/transparent.tex";

    private static readonly float[] ColorRow =
        [1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 1, 0.1f, 0.2f, 5, 0, 0.5f, 0, 0, 0, 0, 0, 0, 0, 0, 0.0078125f, 1, 0, 16, 0, 0, 16];

    /// <summary>
    /// A path nobody has, for an empty texture that the layer brings along. A sync plugin only redraws you for others when something of
    /// the face, the hair or the tail is new, and it tells by the path. So a new name each time makes it do that, together with the layer.
    /// </summary>
    public static string NewSignal() => $"chara/human/c0201/obj/face/censorlayer_{Guid.NewGuid().ToString("N")[..8]}.tex";

    public static bool IsSignal(string path) => path.Contains("/obj/face/censorlayer_", StringComparison.Ordinal);

    /// <summary>For latex: an even surface, and a mask that lets everything through.</summary>
    public const string LatexNormal = "chara/human/c0201/obj/body/b0001/texture/censorlayer_norm.tex";

    public const string LatexMask = "chara/human/c0201/obj/body/b0001/texture/censorlayer_mask.tex";

    /// <summary>For the stand-in, instead of the signal: that one is not black for a layer.</summary>
    public const string PlainRow = "chara/human/c0201/obj/body/b0001/texture/censorlayer_id.tex";

    /// <summary>What is in those two, and in the signal for latex.</summary>
    public const uint Even = 0xFF8080FF, Everything = 0xFFFFFFFF, FirstRow = 0xFF000000;

    /// <summary>A texture of 4 by 4 with one color. With nothing on it, it is like the one of the game that is used otherwise.</summary>
    /// <param name="color">Like 0xAARRGGBB.</param>
    public static byte[] Texture4(uint color = 0)
    {
        var file = new MemoryStream();
        var to = new BinaryWriter(file);
        to.Write(0x00800000u);
        to.Write(0x1450u);
        foreach (ushort size in (ushort[])[4, 4, 1])
            to.Write(size);
        to.Write((byte[])[3, 0]);
        foreach (var start in (uint[])[0, 1, 2, 80, 80 + 64, 80 + 64 + 16])
            to.Write(start);
        to.Write(new byte[4 * 10]);
        for (var i = 0; i < 16 + 4 + 1; i++)
            to.Write(color);
        return file.ToArray();
    }

    /// <param name="signal">From <see cref="NewSignal"/>, or null for none.</param>
    public static byte[] Make(CensorStyle style, int bone = 0, string? signal = null)
    {
        (uint Id, float[] Values)[] settings =
        [
            (0x29AC0223, [0]), (0xB5545FBB, [1]), (Mode, [style.Kind switch { CensorKind.Blocks3D => 15, CensorKind.Blocks => 1, CensorKind.Blur3D => 2, CensorKind.Blur => 3, _ => 4 }]),
            (Size, [style.Size]), (0xC4647F37, [0]), (0x39551220, [0]), (Bone, [bone]), (0x38A64362, [0, 1.1f, 0.03f]), (Pull, [style.Distance])
        ];

        if (style.NeedsColor)
            settings = [.. settings, .. ColorShader.Settings.Select((id, i) => (id, (float[])[i < 3 ? LightOf(style.Color)[i] : 1]))];

        var colors = Enumerable.Repeat(ColorRow, 32).SelectMany(r => r).ToArray();
        // Two rows are a little different in the materials that were tried in the game, so they are here too.
        (colors[(14 * 32) + 27], colors[(15 * 32) + 27], colors[(15 * 32) + 21]) = (1, 1, 1);
        for (var i = 0; i < 3; i++)
            (colors[(15 * 32) + i], colors[(15 * 32) + 4 + i]) = (0.96045f, 0.4624f);

        // The key is the way it is drawn that only the changed shader has.
        return Write([Texture, Texture, signal ?? Texture], "characterglass.shpk", 0x0001C535, colors, [(0xE8DA5B62, 0x764D8337)], settings,
            [(0x0C5EC1F1, 0xF8015), (0x8A4E82B6, 0xF8355), (0x565F8FD8, 0xF8000)], 0x11);
    }

    /// <summary>
    /// Latex: the skin gets the material of clothes, with nothing on it but a color and a shine. The game's own shader does that, so
    /// nothing else is needed.
    /// </summary>
    /// <param name="signal">From <see cref="NewSignal"/>. It says which row of the colors to use, and is black: all rows are the same.</param>
    public static byte[] MakeLatex(CensorStyle style, string signal)
    {
        var shine = Math.Clamp(style.Shine, 0, 1);
        var row = new float[32];
        for (var i = 0; i < 3; i++)
        {
            row[i] = LightOf(style.Color)[i];
            // Without any of this even a rough thing has a pale edge.
            row[4 + i] = MathF.Sqrt(shine);
        }

        // How rough it is, and how much of the picture with the reflections is on it (the sixth one of the game).
        (row[16], row[21], row[27]) = (RoughOf(shine), shine, 5);
        // The rest is what a plain material has: no pattern, and no soft edge like cloth. The first one was the strength of the shine
        // in older materials, and those of latex still have it high.
        (row[3], row[11], row[14], row[25], row[28], row[31]) = (1 + (19 * shine), 1, 5, 0.0078125f, 16, 16);
        return Write([LatexNormal, LatexMask, signal], "character.shpk", 0x00000534, [.. Enumerable.Repeat(row, 32).SelectMany(r => r)],
            [(0xD2777173, 0xF35F5131), (0xF52CCF05, 0xA7D2FF60)], [(0x59BDA0B1, [1])],
            [(0x0C5EC1F1, 0xF8340), (0x8A4E82B6, 0xF8340), (0x565F8FD8, 0xF8340)], 0xD);
    }

    /// <summary>For skin that has no layer yet: matte, and in the color of the layer, or black.</summary>
    public static byte[] MakePlain(CensorStyle style) => MakeLatex(new CensorStyle(CensorKind.Latex, 0, 0, style.Kind == CensorKind.Color ? style.Color : 0), PlainRow);

    /// <summary>The way a material file is written. Everything has one set of texture places and one of colors.</summary>
    /// <param name="settings">For the shader. The textures go with the samplers, one after the other.</param>
    internal static byte[] Write(string[] textures, string shader, uint about, float[] colors, (uint Key, uint Value)[] keys, (uint Id, float[] Values)[] settings,
        (uint Id, uint Flags)[] samplers, uint flags)
    {
        string[] all = [.. textures, "map1", "colorSet1", shader];
        var starts = all.Select((_, i) => all.Take(i).Sum(n => n.Length + 1)).ToArray();
        var names = Encoding.ASCII.GetBytes(string.Concat(all.Select(n => n + "\0")));
        Array.Resize(ref names, (names.Length + 3) / 4 * 4);

        var file = new MemoryStream();
        var to = new BinaryWriter(file);
        to.Write(0x01030000u);
        to.Write((ushort)0);
        to.Write((ushort)(2 * colors.Length));
        to.Write((ushort)names.Length);
        to.Write((ushort)starts[^1]);
        to.Write((byte[])[(byte)textures.Length, 1, 1, 4]);
        foreach (var start in starts.SkipLast(1))
            to.Write((uint)start);
        to.Write(names);
        to.Write(about);
        foreach (var color in colors)
            to.Write((Half)color);

        to.Write((ushort)settings.Sum(s => 4 * s.Values.Length));
        to.Write((ushort)keys.Length);
        to.Write((ushort)settings.Length);
        to.Write((ushort)samplers.Length);
        to.Write(flags);
        foreach (var (key, value) in keys)
        {
            to.Write(key);
            to.Write(value);
        }

        var at = 0;
        foreach (var (id, values) in settings)
        {
            to.Write(id);
            to.Write((ushort)at);
            to.Write((ushort)(4 * values.Length));
            at += 4 * values.Length;
        }

        for (var i = 0; i < samplers.Length; i++)
        {
            to.Write(samplers[i].Id);
            to.Write(samplers[i].Flags);
            to.Write((uint)i);
        }

        foreach (var value in settings.SelectMany(s => s.Values))
            to.Write(value);
        file.Position = 4;
        to.Write((ushort)file.Length);
        return file.ToArray();
    }

    /// <summary>From matte to nearly a mirror.</summary>
    public static float RoughOf(float shine) => 1 - (0.9f * Math.Clamp(shine, 0, 1));

    /// <summary>Red, green and blue as the amount of light.</summary>
    public static float[] LightOf(int color) => [Light((color >> 16) & 255), Light((color >> 8) & 255), Light(color & 255)];

    /// <summary>The game works with the amount of light, and a color like #808080 is not half of it.</summary>
    private static float Light(int value) => value / 255f is var part && part <= 0.04045f ? part / 12.92f : MathF.Pow((part + 0.055f) / 1.055f, 2.4f);
}
