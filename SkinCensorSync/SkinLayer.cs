using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

using static SkinCensorSync.ModelFile;

namespace SkinCensorSync;

/// <summary>
/// Puts a second mesh over every mesh with skin in a character model. It uses the same corners and triangles as the skin and only
/// has another material, so it always has its shape. The data of the model stays as it is, only the tables in front of it grow. The game's
/// own faces first become like modded ones.
/// Without a bone it is the same as "model" in tools/censor-layer.py, and works for models with several levels of detail too.
/// </summary>
public static class SkinLayer
{
    /// <summary>The last part of the name of the material of a layer, before the number of its bone.</summary>
    private const string Material = "censorlayer";

    /// <summary>The start of the last part of a name that leads to the real skin, while its own name leads to a stand-in.</summary>
    private const string Real = "censorskin_";

    /// <summary>
    /// The blocks are lined up from a bone, which the shader finds by its place in the list of the mesh. Every part of the body has
    /// another list, so all of them get the hips, or the blocks of two parts do not fit together where they meet.
    /// </summary>
    public const string Hips = "j_kosi";

    private static readonly Regex BodyMaterial = new(@"^(/?mt_c\d{4}[bf]\d{4}_)([^/]+)\.mtrl$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>"bibo" for "mt_c0201b0001_bibo.mtrl", "fac_a" for "mt_c0801f0001_fac_a.mtrl"; null when it is no material of a body or a face.</summary>
    public static string? KindOf(string material) => BodyMaterial.Match(material) is { Success: true } found ? found.Groups[2].Value : null;

    public static bool IsLayer(string material) => KindOf(material)?.StartsWith(Material, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The name that the layer has next to this skin.</summary>
    /// <param name="bone">The place of the hips in the list of the mesh, or null for a layer without that.</param>
    public static string NameNextTo(string skin, int? bone) => BodyMaterial.Replace(skin, $"${{1}}{Material}{bone}.mtrl");

    /// <summary>The name next to this one for another kind of skin, like "a".</summary>
    public static string NameOfKind(string skin, string kind) => BodyMaterial.Replace(skin, $"${{1}}{kind}.mtrl");

    /// <summary>The name that leads to the real skin while there is a stand-in, or the same one when it is that already.</summary>
    public static string RealNameOf(string skin) => KindOf(skin) is { } kind && !IsReal(skin) ? NameOfKind(skin, Real + kind) : skin;

    public static bool IsReal(string skin) => KindOf(skin)?.StartsWith(Real, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>The name that the skin has without all of this.</summary>
    public static string UsualNameOf(string skin) => IsReal(skin) ? NameOfKind(skin, KindOf(skin)![Real.Length..]) : skin;

    /// <summary>Gives the skin in a model the name that leads to the real one. Nothing else changes.</summary>
    /// <param name="kinds">The kinds of skin that have a stand-in.</param>
    public static byte[] WithRealSkin(byte[] data, IReadOnlySet<string> kinds)
    {
        var model = new ModelFile(data);
        if (!model.Write().AsSpan().SequenceEqual(data))
            throw new InvalidDataException("it cannot be written back the same");
        var names = model.Materials.Select(model.NameAt).ToArray();
        var wanted = names.Select(n => KindOf(n) is { } kind && kinds.Contains(kind) ? RealNameOf(n) : n).ToArray();
        for (var i = 0; i < names.Length; i++)
        {
            if (wanted[i] != names[i])
                model.Materials[i] = model.AddName(wanted[i]);
        }

        if (wanted.SequenceEqual(names))
            return data;
        var result = model.Finish(data.Length);
        var (old, made) = (new ModelFile(data), new ModelFile(result));
        if (!made.Write().AsSpan().SequenceEqual(result) || !made.Data.AsSpan().SequenceEqual(old.Data) || !made.SameBonesAs(old) || !made.Materials.Select(made.NameAt).SequenceEqual(wanted)
            || !made.Meshes.Zip(old.Meshes).All(m => m.First.AsSpan().SequenceEqual(m.Second)) || made.Meshes.Count != old.Meshes.Count)
            throw new InvalidDataException("the result was not what it should be");
        return result;
    }

    /// <param name="Data">Empty when it has nothing to cover: no skin, or none of the parts that were asked for.</param>
    /// <param name="Bone">The place of the hips, the same for every layer in it.</param>
    /// <param name="Found">Which of the parts are in it, when only some were asked for.</param>
    public sealed record Layered(byte[] Data, int? Bone, BodyParts Found = BodyParts.All);

    /// <summary>What a layer has of a mesh when it only covers a part of the body.</summary>
    /// <param name="Parts">The parts of the mesh, and how many corners of its triangles each has. Those without any are left out.</param>
    private sealed record Piece(int Level, LayerMesh Mesh, List<(byte[] Submesh, int Count)> Parts);

    /// <param name="skins">Which materials of a body are skin, like "bibo". Null for all of it, like a face with its eyes and lashes.</param>
    /// <param name="hips">Whether to line the blocks up from the hips.</param>
    /// <param name="parts">What to cover of the body. For less than all of it the layer gets triangles of its own.</param>
    /// <exception cref="InvalidDataException">The model has something that this does not know. The message is for people.</exception>
    public static Layered Add(byte[] data, IReadOnlySet<string>? skins, bool hips = true, BodyParts parts = BodyParts.All)
    {
        var model = new ModelFile(data);
        if (!model.Write().AsSpan().SequenceEqual(data))
            throw new InvalidDataException("it cannot be written back the same");
        if (model.Materials.Any(m => IsLayer(model.NameAt(m))))
            throw new InvalidDataException("it has a layer already, from another mod");
        if (model.HasPoints)
            model = new ModelFile(data = Nearest(data));

        var covered = model.Meshes.Select((mesh, i) => (mesh, i)).Where(m => skins is null || (KindOf(model.MaterialOf(m.mesh)) is { } kind && skins.Contains(kind))).Select(m => m.i).ToHashSet();
        // Some clothes have the material of the skin in their list, but nothing that is drawn with it.
        if (covered.Count == 0 && skins is not null && model.Materials.Any(m => KindOf(model.NameAt(m)) is { } kind && skins.Contains(kind)))
            return new Layered([], null);
        // The game can load a skin for a slot that nothing in the model asks for, like with a hat.
        if (covered.Count == 0 && skins is not null && model.Materials.All(m => KindOf(model.NameAt(m)) is null))
            return new Layered([], null);
        if (covered.Count == 0)
            throw new InvalidDataException("no skin was found in it");

        var pieces = new Dictionary<byte[], Piece>();
        var found = BodyParts.All;
        if (parts != BodyParts.All)
        {
            (pieces, found) = Find(model, covered, parts);
            if (pieces.Count == 0)
                return new Layered([], null);
            covered = [.. pieces.Keys.Select(m => model.Meshes.IndexOf(m))];
        }

        // A mod can call a material whatever it wants. The layer then takes the name of another one of the model.
        var usual = model.Materials.Select(model.NameAt).FirstOrDefault(m => KindOf(m) is not null) ?? throw new InvalidDataException("its materials have names that are not known");
        var bone = hips ? model.PlaceOf(Hips, [.. covered.Select(i => (int)Get<ushort>(model.Meshes[i], 14)).Distinct()]) : (int?)null;
        var materials = new Dictionary<string, ushort>();
        foreach (var name in covered.Order().Select(i => LayerOf(model.Meshes[i])))
        {
            if (materials.ContainsKey(name))
                continue;
            if (model.Materials.Count >= 10)
                throw new InvalidDataException("it has too many materials already, the game takes ten");

            materials[name] = (ushort)model.Materials.Count;
            model.Materials.Add(model.AddName(name));
        }

        // The layers of a level of detail go right behind its own meshes, and everything after those moves up.
        // Some models use the same meshes for more than one level, so those are done together.
        var done = new HashSet<byte[]>();
        var copies = new List<Copy>();
        var added = 0;
        for (var l = 2; l >= 0; l--)
        {
            if (done.Contains(model.Lods[l]))
                continue;

            var (first, count) = (Get<ushort>(model.Lods[l], 0), Get<ushort>(model.Lods[l], 2));
            var same = model.Lods.Where(o => Get<ushort>(o, 0) == first && Get<ushort>(o, 2) == count).ToArray();
            done.UnionWith(same);
            var layers = Enumerable.Range(first, count).Where(covered.Contains).ToArray();
            if (layers.Length == 0)
                continue;

            var end = first + count;
            for (var i = 0; i < layers.Length; i++)
            {
                var layer = model.Meshes[layers[i]].ToArray();
                var submeshes = model.PartsOf(layer).Select(p => p.ToArray()).ToList();
                Set(layer, 8, materials[LayerOf(layer)]);
                Set(layer, 10, checked((ushort)model.Submeshes.Count));
                if (pieces.TryGetValue(model.Meshes[layers[i]], out var piece))
                {
                    var before = model.Data.Length;
                    (submeshes, var copy) = TakeOver(model, model.Meshes[layers[i]], layer, piece);
                    copies.Add(copy);
                    added += model.Data.Length - before;
                }

                model.Submeshes.AddRange(submeshes);
                model.Meshes.Insert(end + i, layer);
                model.Declarations.Insert(end + i, model.Declarations[layers[i]]);
            }

            foreach (var lod in same)
                Set(lod, 2, (ushort)(count + layers.Length));
            foreach (var other in model.Lods)
            {
                // Where its meshes start, and those for water, shadows and fog.
                foreach (var at in (int[])[0, 12, 16, 24])
                {
                    if (Get<ushort>(other, at) >= end && (!same.Contains(other) || at != 0))
                        Set(other, at, (ushort)(Get<ushort>(other, at) + layers.Length));
                }
            }
        }

        Set(model.Head, 4, (ushort)model.Meshes.Count);
        Set(model.Head, 8, (ushort)model.Submeshes.Count);
        Set(model.Head, 10, (ushort)model.Materials.Count);
        Set(model.Header, 14, (ushort)model.Materials.Count);

        if (copies.Count > 0)
            model.CopyShapes(copies);
        var result = model.Finish(data.Length + added);
        if (copies.Count > 0)
            CheckPieces(data, result, copies.Count);
        else
            Check(data, result, covered);
        return new Layered(result, bone, found);

        string LayerOf(byte[] mesh) => NameNextTo(model.MaterialOf(mesh) is var name && KindOf(name) is not null ? name : usual, bone);
    }

    /// <summary>Cuts these parts of the body out of the skin.</summary>
    private static (Dictionary<byte[], Piece> Pieces, BodyParts Found) Find(ModelFile model, IReadOnlySet<int> covered, BodyParts parts)
    {
        var skins = Enumerable.Range(0, 3).Select(l => Enumerable.Range(Get<ushort>(model.Lods[l], 0), Get<ushort>(model.Lods[l], 2)).Where(covered.Contains).Select(i => model.Meshes[i]).ToArray()).ToArray();
        var finder = new BodyFinder(model, skins[0]);
        var wanted = BodyFinder.Each.Where(p => (parts & p) != 0).ToArray();
        var (pieces, found) = (new Dictionary<byte[], Piece>(), BodyParts.All);
        for (var level = 0; level < 3; level++)
        {
            foreach (var mesh in skins[level].Where(m => !pieces.ContainsKey(m)))
            {
                var data = new MeshData(model, level, mesh);
                var inside = finder.In(model, data);
                var layer = new LayerMesh(data, mix =>
                {
                    var most = -1f;
                    foreach (var part in wanted)
                    {
                        var here = inside(mix, part);
                        found |= here > 0 ? part : 0;
                        most = MathF.Max(most, here);
                    }

                    return most;
                });
                var first = Get<uint>(mesh, 16);
                var some = new List<(byte[], int)>();
                foreach (var submesh in model.PartsOf(mesh))
                {
                    var (from, count) = (Get<uint>(submesh, 0) - (long)first, Get<uint>(submesh, 4));
                    if (from < 0 || from + count > data.Indices || count % 3 != 0)
                        throw new InvalidDataException("its parts are not in the order that is known");
                    if (layer.Add((int)from, (int)count) is > 0 and var added)
                        some.Add((submesh.ToArray(), added));
                }

                if (some.Count > 0)
                    pieces[mesh] = new Piece(level, layer, some);
            }
        }

        return (pieces, found);
    }

    /// <summary>Gives a layer the triangles of its piece, with corners of its own.</summary>
    private static (List<byte[]> Submeshes, Copy Copy) TakeOver(ModelFile model, byte[] skin, byte[] layer, Piece piece)
    {
        // The shape keys can need more corners, so they come first.
        var changed = model.ChangesOf(piece.Level, Get<uint>(skin, 16)).ToDictionary(c => c.Number, c => piece.Mesh.With(c.Corners));
        var places = model.AddCorners(piece.Level, new MeshData(model, piece.Level, skin).Write(piece.Mesh.Corners));
        var first = model.AddTriangles(piece.Level, piece.Mesh.Triangles);
        Set(layer, 0, (ushort)piece.Mesh.Corners.Count);
        Set(layer, 4, (uint)piece.Mesh.Triangles.Count);
        Set(layer, 12, (ushort)piece.Parts.Count);
        Set(layer, 16, first);
        for (var s = 0; s < 3; s++)
            Set(layer, 20 + (4 * s), layer[32 + s] == 0 ? 0 : places[s]);

        var at = first;
        foreach (var (submesh, count) in piece.Parts)
        {
            Set(submesh, 0, at);
            Set(submesh, 4, (uint)count);
            at += (uint)count;
        }

        return ([.. piece.Parts.Select(p => p.Submesh)], new Copy(piece.Level, Get<uint>(skin, 16), first, changed));
    }

    /// <summary>The same as <see cref="Check"/> for layers with triangles of their own.</summary>
    private static void CheckPieces(byte[] before, byte[] after, int layers)
    {
        var (old, made) = (new ModelFile(before), new ModelFile(after));
        var fine = made.Write().AsSpan().SequenceEqual(after) && made.SameBonesAs(old, false) && made.Declarations.Count == made.Meshes.Count
                   && made.Meshes.Count == old.Meshes.Count + layers;
        for (var l = 0; fine && l < 3; l++)
        {
            fine = Buffer(made, l, 16, 40).StartsWith(Buffer(old, l, 16, 40)) && Buffer(made, l, 28, 52).StartsWith(Buffer(old, l, 28, 52));
            var (all, own) = (made.Meshes.GetRange(Get<ushort>(made.Lods[l], 0), Get<ushort>(made.Lods[l], 2)), old.Meshes.GetRange(Get<ushort>(old.Lods[l], 0), Get<ushort>(old.Lods[l], 2)));
            var (skins, twins) = (all.Where(m => !IsLayer(made.MaterialOf(m))).ToArray(), all.Where(m => IsLayer(made.MaterialOf(m))).ToArray());
            fine = fine && skins.Length == own.Count && skins.Zip(own).All(m => m.First.AsSpan().SequenceEqual(m.Second) && made.PartsOf(m.First).Zip(old.PartsOf(m.Second)).All(p => p.First.AsSpan().SequenceEqual(p.Second)));
            foreach (var twin in twins)
            {
                // Its corners are behind all others, and all of them are where the skin is.
                var (data, end) = (new MeshData(made, l, twin), Get<uint>(twin, 16));
                fine = fine && Get<uint>(twin, 20) >= Get<uint>(old.Header, 40 + (4 * l)) && end >= Get<uint>(old.Header, 52 + (4 * l)) / 2 && skins.Any(s => s.AsSpan(32).SequenceEqual(twin.AsSpan(32)) && IsIn(new MeshData(made, l, s), data));
                foreach (var part in made.PartsOf(twin))
                {
                    fine &= Get<uint>(part, 0) == end;
                    end += Get<uint>(part, 4);
                }

                fine &= end == Get<uint>(twin, 16) + Get<uint>(twin, 4);
            }
        }

        if (!fine)
            throw new InvalidDataException("the result was not what it should be");

        static ReadOnlySpan<byte> Buffer(ModelFile model, int level, int place, int size)
            => Get<uint>(model.Header, size + (4 * level)) is > 0 and var count ? model.Data.AsSpan((int)Get<uint>(model.Header, place + (4 * level)) - model.Start, (int)count) : [];
        static bool IsIn(MeshData skin, MeshData layer)
        {
            // Some bodies have a mesh with nothing in it.
            if (skin.Corners == 0)
                return false;
            var all = Enumerable.Range(0, skin.Corners).Select(skin.At).ToArray();
            var (least, most) = (all.Aggregate(Vector3.Min) - new Vector3(0.001f), all.Aggregate(Vector3.Max) + new Vector3(0.001f));
            return Enumerable.Range(0, layer.Corners).Select(layer.At).All(p => Vector3.Clamp(p, least, most) == p);
        }
    }

    /// <summary>Reads the result again. A wrong model can crash the game, so it is better not to have one.</summary>
    private static void Check(byte[] before, byte[] after, IReadOnlySet<int> covered)
    {
        var (old, made) = (new ModelFile(before), new ModelFile(after));
        var fine = made.Write().AsSpan().SequenceEqual(after) && made.Data.AsSpan().SequenceEqual(old.Data) && made.SameBonesAs(old);
        var own = made.Meshes.Where(m => !IsLayer(made.MaterialOf(m))).ToArray();
        var layers = made.Meshes.Where(m => IsLayer(made.MaterialOf(m))).ToArray();
        fine &= own.Length == old.Meshes.Count && layers.Length == covered.Count && made.Declarations.Count == made.Meshes.Count;
        fine = fine && own.Zip(old.Meshes).All(m => m.First.AsSpan().SequenceEqual(m.Second));
        for (var i = 0; fine && i < made.Meshes.Count; i++)
        {
            // Every one is the same as before besides the material and the place of its parts.
            var twin = old.Meshes.FindIndex(m => m.AsSpan(0, 8).SequenceEqual(made.Meshes[i].AsSpan(0, 8)) && m.AsSpan(12).SequenceEqual(made.Meshes[i].AsSpan(12)));
            fine = twin >= 0 && made.Declarations[i].AsSpan().SequenceEqual(old.Declarations[twin]) && Parts(made, made.Meshes[i]).SequenceEqual(Parts(old, old.Meshes[twin]));
        }

        for (var l = 0; fine && l < 3; l++)
        {
            var (a, b) = (old.Lods[l], made.Lods[l]);
            fine = Meshes(old, a).SequenceEqual(Meshes(made, b).Where(m => !IsLayer(m)))
                   && Get<ushort>(b, 0) + Get<ushort>(b, 2) <= made.Meshes.Count;
        }

        if (!fine)
            throw new InvalidDataException("the result was not what it should be");

        static IEnumerable<string> Parts(ModelFile model, byte[] mesh) => model.Submeshes.GetRange(Get<ushort>(mesh, 10), Get<ushort>(mesh, 12)).Select(Convert.ToHexString);
        static IEnumerable<string> Meshes(ModelFile model, byte[] lod) => model.Meshes.GetRange(Get<ushort>(lod, 0), Get<ushort>(lod, 2)).Select(model.MaterialOf);
    }
}
