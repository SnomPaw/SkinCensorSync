using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

using static SkinCensorSync.ModelFile;

namespace SkinCensorSync;

/// <summary>
/// Turns a face into a closed mask, like latex that is stretched over it: the eyes and the mouth are sealed, and the nose, the lips and
/// the cheeks still show. The mask is a mesh of its own right in front of the skin. It gets the room of a mesh that nobody sees
/// behind it, so the file keeps its size. The game's own faces have no such mesh, so they first become like modded ones and get room for
/// it. The skin keeps still under it, or the mouth would come through when it moves.
/// </summary>
public static class FaceMask
{
    private const string Skin = "fac_a";
    private const string Eyes = "iri_a";
    private const string Head = "j_kao";

    /// <summary>The bones that move the face. All others, like the neck and the ears, still do what they did.</summary>
    private const string FaceBones = "j_f_";

    /// <summary>How many squares the mask has, and the least that still looks like a face.</summary>
    private const int Wide = 72, High = 64, LeastWide = 48;

    /// <summary>How many directions are looked at for each line, over 124 degrees.</summary>
    private const int Rays = 181;

    // What is a position, a normal and so on in the description of a corner, and how it is written.
    private const byte Position = 0, Weights = 1, Bones = 2, Normal = 3, Tangent = 5, Tangent2 = 6, Color = 7, Texture = 4;

    /// <summary>The corners of the mask, line by line from the chin up.</summary>
    /// <param name="Width">How many corners a line has.</param>
    /// <param name="Chin">How high the chin is.</param>
    private sealed record Shape(Vector3[] Corners, Vector3[] Normals, int Width, float Chin);

    /// <summary>A corner at the lower edge of the neck.</summary>
    /// <param name="Down">Where the skin would go on.</param>
    /// <param name="Moved">The bones it moves with, and how much.</param>
    private sealed record Rim(Vector3 At, Vector3 Normal, Vector3 Down, (string Bone, byte Weight)[] Moved);

    /// <exception cref="InvalidDataException">The face has something that this does not know. The message is for people.</exception>
    public static byte[] Make(byte[] data)
    {
        var model = new ModelFile(data);
        if (!model.Write().AsSpan().SequenceEqual(data))
            throw new InvalidDataException("it cannot be written back the same");
        if (model.Materials.Any(m => SkinLayer.IsLayer(model.NameAt(m))))
            throw new InvalidDataException("it has a layer already, from another mod");
        if (model.HasPoints || model.HasMoreLevels)
        {
            data = Nearest(data);
            model = new ModelFile(data);
            // Nothing in the game's own faces has enough corners for it.
            var others = Enumerable.Range(0, model.Meshes.Count).Where(i => SkinLayer.KindOf(model.MaterialOf(model.Meshes[i])) != Skin).ToArray();
            if (others.Length > 0)
                data = WithRoom(data, others.MaxBy(i => Get<ushort>(model.Meshes[i], 0)), (Wide + 1) * (High + 1), 6 * Wide * High);
            model = new ModelFile(data);
        }

        if (Get<ushort>(model.Lods[0], 2) != model.Meshes.Count)
            throw new InvalidDataException("only faces with one level of detail can get a mask");

        var parts = model.Meshes.Select((mesh, i) => new Part(model, mesh, model.Declarations[i], SkinLayer.KindOf(model.MaterialOf(mesh)), data.Length)).ToArray();
        var skins = parts.Where(p => p.Kind == Skin).ToArray();
        var eyes = parts.Where(p => p.Kind == Eyes).ToArray();
        // Lashes, brows, teeth. The one with the most room becomes the mask.
        var room = parts.Where(p => p.Kind != Skin).MaxBy(p => Math.Min(p.Corners, p.Indices / 6));
        if (skins.Length == 0 || eyes.Length == 0 || room is null)
            throw new InvalidDataException("its parts have names that are not known, so it cannot get a mask");

        var wide = Wide;
        while ((wide + 1) * (HighOf(wide) + 1) > room.Corners || 6 * wide * HighOf(wide) > room.Indices)
            wide--;
        if (wide < LeastWide)
            throw new InvalidDataException("there is not enough room in it for a mask");

        var mask = Stretch([.. skins, .. eyes], eyes, wide, HighOf(wide));
        var outside = skins.Sum(s => s.Facing()) >= 0;

        var material = (ushort)model.Materials.Count;
        if (material >= 10)
            throw new InvalidDataException("it has too many materials already, the game takes ten");
        model.Materials.Add(model.AddName(SkinLayer.NameNextTo(model.MaterialOf(skins[0].Mesh), null)));
        Set(model.Head, 10, (ushort)model.Materials.Count);
        Set(model.Header, 14, (ushort)model.Materials.Count);

        foreach (var skin in skins)
        {
            skin.KeepStill(model);
            Set(skin.Mesh, 8, material);
        }

        foreach (var hidden in parts.Where(p => p.Kind != Skin))
            hidden.Hide();
        room.Become(model, mask, outside);
        Set(room.Mesh, 8, material);
        foreach (var part in model.PartsOf(room.Mesh))
            // Never depends on a feature of the face that was not chosen.
            Set(part, 8, 0u);
        SealNeck(model, skins, [.. parts.Where(p => p.Kind != Skin && p != room)], mask.Chin, material);
        model.KeepShape(parts[0].IndexStart);

        var result = model.Finish(data.Length);
        var made = new ModelFile(result);
        if (!made.Write().AsSpan().SequenceEqual(result) || made.Data.Length != model.Data.Length || made.Meshes.Count != parts.Length || !made.SameBonesAs(new ModelFile(data), false))
            throw new InvalidDataException("the result was not what it should be");
        return result;

        static int HighOf(int wide) => wide * High / Wide;
    }

    /// <summary>
    /// The neck of a body often has more corners than that of a face, so there are cracks where they meet, as thin as a pixel. This is a
    /// collar that starts at the edge of the face and goes down behind the body, so nothing else can be seen through them. When there is
    /// no room for it, the cracks stay.
    /// </summary>
    private static void SealNeck(ModelFile model, Part[] skins, Part[] hidden, float chin, ushort material)
    {
        var (rim, edges) = RimOf(model, skins, chin);
        if (edges.Count == 0)
            return;

        foreach (var part in hidden.Where(p => p.Corners >= 3 * rim.Count && p.Indices >= 12 * edges.Count).OrderByDescending(p => p.Corners))
        {
            var table = Get<ushort>(part.Mesh, 14);
            var places = rim.SelectMany(r => r.Moved).Select(m => m.Bone).Distinct().ToDictionary(b => b, b => model.PlaceOf(b, [table]));
            if (places.Any(p => p.Value > 255 || model.BoneIn(table, p.Value) != p.Key))
                continue;

            for (var i = 0; i < rim.Count; i++)
            {
                var moved = rim[i].Moved.Select(m => ((byte)places[m.Bone], m.Weight)).ToArray();
                // Right behind the edge first, so it is never in front of the body.
                var steps = (ReadOnlySpan<(float Down, float In)>)[(0, 0), (0.001f, 0.0006f), (0.005f, 0.0022f)];
                for (var s = 0; s < 3; s++)
                    part.Put((3 * i) + s, rim[i].At + (rim[i].Down * steps[s].Down) - (rim[i].Normal * steps[s].In), rim[i].Normal, moved);
            }

            part.Connect(edges.SelectMany(e => Enumerable.Range(0, 2).SelectMany(s =>
            {
                var (a, b) = ((3 * e.From) + s, (3 * e.To) + s);
                return (int[])[b, a, a + 1, b, a + 1, b + 1];
            })));
            Set(part.Mesh, 8, material);
            foreach (var submesh in model.PartsOf(part.Mesh))
                Set(submesh, 8, 0u);
            return;
        }
    }

    /// <summary>The open edge that goes below the chin, all around the neck. Corners that are at the same place count as one.</summary>
    private static (List<Rim> Rim, List<(int From, int To)> Edges) RimOf(ModelFile model, Part[] skins, float chin)
    {
        var edges = new Dictionary<(Place, Place), (Part Part, int From, int To, int Third, int Count)>();
        foreach (var skin in skins)
        {
            foreach (var (a, b, c) in skin.Corners3())
            {
                foreach (var (from, to, third) in ((int, int, int)[])[(a, b, c), (b, c, a), (c, a, b)])
                {
                    var (p, q) = (Place.Of(skin.At(from)), Place.Of(skin.At(to)));
                    if (p == q)
                        continue;
                    var key = p.CompareTo(q) < 0 ? (p, q) : (q, p);
                    edges[key] = (skin, from, to, third, edges.TryGetValue(key, out var before) ? before.Count + 1 : 1);
                }
            }
        }

        // The back of the neck is higher than the chin, so this goes on from what is below it.
        var ends = edges.Where(e => e.Value.Count == 1).ToArray();
        var next = ends.SelectMany(e => ((Place, Place)[])[(e.Key.Item1, e.Key.Item2), (e.Key.Item2, e.Key.Item1)]).ToLookup(e => e.Item1, e => e.Item2);
        var neck = ends.Where(e => e.Value.Part.At(e.Value.From).Y < chin && e.Value.Part.At(e.Value.To).Y < chin).Select(e => e.Key.Item1).ToHashSet();
        for (var look = new Queue<Place>(neck); look.TryDequeue(out var place);)
        {
            foreach (var other in next[place].Where(neck.Add))
                look.Enqueue(other);
        }

        var numbers = new Dictionary<Place, int>();
        var found = new List<(Part Part, int Corner, Vector3 Down)>();
        var open = new List<(int, int)>();
        foreach (var (part, from, to, third, _) in ends.Where(e => neck.Contains(e.Key.Item1)).Select(e => e.Value))
        {
            var (a, b) = (part.At(from), part.At(to));
            var along = Vector3.Normalize(b - a);
            var away = ((a + b) / 2) - part.At(third);
            away = Vector3.Normalize(away - (along * Vector3.Dot(away, along)));
            open.Add((Number(from), Number(to)));

            int Number(int corner)
            {
                var place = Place.Of(part.At(corner));
                if (!numbers.TryGetValue(place, out var number))
                {
                    numbers[place] = number = found.Count;
                    found.Add((part, corner, Vector3.Zero));
                }

                found[number] = found[number] with { Down = found[number].Down + away };
                return number;
            }
        }

        var rim = found.Select(f =>
        {
            var normal = Vector3.Normalize(f.Part.NormalAt(f.Corner));
            return new Rim(f.Part.At(f.Corner), normal, Vector3.Normalize(f.Down - (normal * Vector3.Dot(f.Down, normal))), f.Part.MovedBy(model, f.Corner));
        }).ToList();
        return rim.All(r => float.IsFinite(r.Down.X + r.Normal.X) && r.Moved.Length > 0) ? (rim, open) : ([], []);
    }

    /// <summary>In steps of a twentieth of a millimetre.</summary>
    private readonly record struct Place(int X, int Y, int Z) : IComparable<Place>
    {
        public static Place Of(Vector3 at) => new((int)MathF.Round(at.X * 20000), (int)MathF.Round(at.Y * 20000), (int)MathF.Round(at.Z * 20000));

        public int CompareTo(Place other) => (X, Y, Z).CompareTo((other.X, other.Y, other.Z));
    }

    /// <summary>
    /// Looks at the face from all around, from a line in the middle of the head, and remembers how far out it is. That is then stretched:
    /// around the eyes until nothing goes in anymore, and elsewhere only over narrow gaps, like the one between the lips.
    /// </summary>
    private static Shape Stretch(Part[] solid, Part[] eyes, int wide, int high)
    {
        var positions = eyes.SelectMany(e => e.Positions()).ToArray();
        var (eyeTop, eyeLow, eyeSide) = (positions.Max(p => p.Y), positions.Min(p => p.Y), positions.Max(p => MathF.Abs(p.X)));
        // All distances were tried on heads with the eyes 45 mm out. Other people are bigger or smaller.
        var size = eyeSide / 0.045f;
        if (size is < 0.4f or > 2.5f)
            throw new InvalidDataException("its eyes are not where they should be");

        var triangles = solid.SelectMany(s => s.Triangles()).ToArray();
        var chin = ChinOf(triangles, eyeTop, eyeLow, size);
        var from = chin + (0.007f * size);
        var step = (eyeTop + (0.026f * size) - from) / high;

        var half = MathF.PI * 62 / 180;
        var far = new float[high + 1][];
        var normals = new Vector3[high + 1][];
        var reach = new float[high + 1];
        for (var i = 0; i <= high; i++)
        {
            var y = from + (i * step);
            (far[i], normals[i]) = Look(triangles, y, half, size);
            // As far to the side as the face is wide there, but never over the edge of the jaw.
            var width = WidthAt(y, chin, eyeLow, eyeSide, size);
            var ray = Rays / 2;
            while (ray < Rays - 1 && far[i][ray] * MathF.Sin(AngleOf(ray, half)) < width && far[i][ray + 1] > far[i][ray] - (0.005f * size))
                ray++;
            reach[i] = AngleOf(ray, half);
        }

        for (var n = 0; n < 40; n++)
        {
            var old = (float[])reach.Clone();
            for (var i = 1; i < high; i++)
                reach[i] = (old[i - 1] + (2 * old[i]) + old[i + 1]) / 4;
        }

        var skin = new float[high + 1, wide + 1];
        var around = new Vector3[high + 1, wide + 1];
        var pull = new float[high + 1, wide + 1];
        var cheek = new float[high + 1, wide + 1];
        for (var i = 0; i <= high; i++)
        {
            for (var j = 0; j <= wide; j++)
            {
                var angle = Angle(i, j);
                var ray = Math.Clamp((angle + half) / (2 * half) * (Rays - 1), 0, Rays - 1.001f);
                var (at, part) = ((int)ray, ray - MathF.Floor(ray));
                skin[i, j] = float.Lerp(far[i][at], far[i][at + 1], part);
                around[i, j] = Vector3.Lerp(normals[i][at], normals[i][at + 1], part);
                var (x, y) = (MathF.Abs(skin[i, j] * MathF.Sin(angle)), from + (i * step));
                var eye = new Vector2((x - (eyeSide * 0.62f)) / 0.027f, (y - ((eyeTop + eyeLow) / 2)) / 0.019f) / size;
                pull[i, j] = Smooth(2 - (1.3f * eye.Length()));
                cheek[i, j] = Smooth((eye.Length() - 1.1f) / 0.9f) * Smooth((x - (0.026f * size)) / (0.008f * size));
            }
        }

        // First everything that is narrower than a few lines is filled from top to bottom, and then the rest goes back.
        var least = Pick(Pick(skin, MathF.Max), MathF.Min);
        for (var i = 0; i <= high; i++)
        {
            for (var j = 0; j <= wide; j++)
                least[i, j] += 0.001f * size;
        }

        var mask = least;
        for (var n = 0; n < 400; n++)
            mask = Relax(mask, (i, j) => pull[i, j], (i, j) => least[i, j]);
        for (var n = 0; n < 6; n++)
            mask = Relax(mask, (_, _) => 0.6f, (i, j) => skin[i, j] + (0.0005f * size));

        var corners = new Vector3[(high + 1) * (wide + 1)];
        for (var i = 0; i <= high; i++)
        {
            for (var j = 0; j <= wide; j++)
            {
                // The edge goes into the skin, so it cannot be seen.
                var under = skin[i, j] - (0.0008f * size);
                // The cheeks and the jaw have nothing to hide. From the front the edge of the mask is right on the jaw, so if it was farther out
                // there, it would look like a dent.
                var over = float.Lerp(mask[i, j], MathF.Min(mask[i, j], skin[i, j] + (0.0004f * size)), cheek[i, j]);
                var distance = under + ((over - under) * Smooth(MathF.Min(Math.Min(i, high - i) / 5f, Math.Min(j, wide - j) / 10f)));
                var angle = Angle(i, j);
                corners[(i * (wide + 1)) + j] = new Vector3(distance * MathF.Sin(angle), from + (i * step), distance * MathF.Cos(angle));
            }
        }

        var shown = new Vector3[corners.Length];
        for (var i = 0; i <= high; i++)
        {
            for (var j = 0; j <= wide; j++)
            {
                var across = Corner(i, Math.Min(j + 1, wide)) - Corner(i, Math.Max(j - 1, 0));
                var up = Corner(Math.Min(i + 1, high), j) - Corner(Math.Max(i - 1, 0), j);
                var own = Vector3.Normalize(Vector3.Cross(across, up));
                // Near the edge the light falls like on the skin next to it.
                shown[(i * (wide + 1)) + j] = Vector3.Normalize(Vector3.Lerp(Vector3.Normalize(around[i, j]), own, Smooth((FromEdge(i, j) - 2) / 9f)));
            }
        }

        if (corners.Concat(shown).Any(c => !float.IsFinite(c.X + c.Y + c.Z)))
            throw new InvalidDataException("no mask fits on it");
        return new Shape(corners, shown, wide + 1, chin);

        float Angle(int i, int j) => ((2f * j / wide) - 1) * reach[i];
        int FromEdge(int i, int j) => Math.Min(Math.Min(i, high - i), Math.Min(j, wide - j));
        Vector3 Corner(int i, int j) => corners[(i * (wide + 1)) + j];
    }

    private static float AngleOf(int ray, float half) => ((2f * ray / (Rays - 1)) - 1) * half;

    private static float Smooth(float part)
    {
        part = Math.Clamp(part, 0, 1);
        return part * part * (3 - (2 * part));
    }

    /// <summary>Straight ahead from the eyes down, until it suddenly goes back to the neck.</summary>
    private static float ChinOf(Triangle[] triangles, float eyeTop, float eyeLow, float size)
    {
        var last = 0f;
        for (var y = eyeTop; y > eyeTop - (0.13f * size); y -= 0.001f * size)
        {
            var now = Outermost(triangles.Where(t => t.Crosses(y)).ToArray(), y, 0, size).Distance;
            if (y < eyeLow - (0.045f * size) && now < last - (0.015f * size))
                return y;
            last = now;
        }

        throw new InvalidDataException("its chin was not found");
    }

    private static float WidthAt(float y, float chin, float eyeLow, float eyeSide, float size)
    {
        var (low, mouth, eyes) = (chin + (0.007f * size), chin + (0.027f * size), eyeLow - (0.008f * size));
        var (atLow, atMouth, atEyes) = (0.024f * size, 0.038f * size, eyeSide + (0.013f * size));
        return y <= mouth ? float.Lerp(atLow, atMouth, Smooth((y - low) / (mouth - low))) : float.Lerp(atMouth, atEyes, Smooth((y - mouth) / (eyes - mouth)));
    }

    private static (float[] Distances, Vector3[] Normals) Look(Triangle[] all, float y, float half, float size)
    {
        var near = all.Where(t => t.Crosses(y)).ToArray();
        var (distances, normals) = (new float[Rays], new Vector3[Rays]);
        for (var ray = 0; ray < Rays; ray++)
        {
            (distances[ray], normals[ray]) = Outermost(near, y, AngleOf(ray, half), size);
            if (distances[ray] <= 0)
                throw new InvalidDataException("there is a hole in it, so it cannot get a mask");
        }

        return (distances, normals);
    }

    private static (float Distance, Vector3 Normal) Outermost(Triangle[] near, float y, float angle, float size)
    {
        var way = new Vector3(MathF.Sin(angle), 0, MathF.Cos(angle));
        var best = (Distance: 0f, Normal: way);
        foreach (var t in near)
        {
            var (e1, e2) = (t.B - t.A, t.C - t.A);
            var h = Vector3.Cross(way, e2);
            var flat = Vector3.Dot(e1, h);
            if (MathF.Abs(flat) < 1e-12f)
                continue;

            var s = new Vector3(0, y, 0) - t.A;
            var u = Vector3.Dot(s, h) / flat;
            var q = Vector3.Cross(s, e1);
            var v = Vector3.Dot(way, q) / flat;
            var distance = Vector3.Dot(e2, q) / flat;
            // A little over the edge counts, or a ray could go through between two triangles.
            if (u < -1e-4f || v < -1e-4f || u + v > 1.0001f || distance < 0.02f * size || distance <= best.Distance)
                continue;

            var normal = ((1 - u - v) * t.NormalA) + (u * t.NormalB) + (v * t.NormalC);
            best = (distance, normal.LengthSquared() > 1e-6f ? Vector3.Normalize(normal) : way);
        }

        return best;
    }

    /// <summary>The farthest or the nearest of the lines above and below.</summary>
    private static float[,] Pick(float[,] field, Func<float, float, float> pick)
    {
        const int lines = 3;
        var (high, wide) = (field.GetLength(0), field.GetLength(1));
        var result = new float[high, wide];
        for (var i = 0; i < high; i++)
        {
            for (var j = 0; j < wide; j++)
            {
                result[i, j] = field[i, j];
                for (var k = Math.Max(0, i - lines); k <= Math.Min(high - 1, i + lines); k++)
                    result[i, j] = pick(result[i, j], field[k, j]);
            }
        }

        return result;
    }

    /// <summary>One step of stretching: everything goes to where its neighbors are, but never into the face.</summary>
    private static float[,] Relax(float[,] field, Func<int, int, float> pull, Func<int, int, float> least)
    {
        var result = (float[,])field.Clone();
        for (var i = 1; i < field.GetLength(0) - 1; i++)
        {
            for (var j = 1; j < field.GetLength(1) - 1; j++)
            {
                var middle = (field[i - 1, j] + field[i + 1, j] + field[i, j - 1] + field[i, j + 1]) / 4;
                result[i, j] = MathF.Max(field[i, j] + ((middle - field[i, j]) * pull(i, j)), least(i, j));
            }
        }

        return result;
    }

    private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, Vector3 NormalA, Vector3 NormalB, Vector3 NormalC)
    {
        public bool Crosses(float y) => MathF.Min(A.Y, MathF.Min(B.Y, C.Y)) <= y && MathF.Max(A.Y, MathF.Max(B.Y, C.Y)) >= y;
    }

    /// <summary>A mesh, with its corners in the data of the model.</summary>
    private sealed class Part
    {
        public readonly byte[] Mesh;
        public readonly string? Kind;
        public readonly int Corners;
        public readonly int Indices;

        /// <summary>Where the numbers of the corners of all meshes start.</summary>
        public readonly int IndexStart;

        private readonly byte[] _data;
        private readonly int _first;
        private readonly (int Start, int Stride)[] _streams;
        private readonly (int Stream, int Offset, byte Type, byte Usage, byte Number)[] _elements;

        public Part(ModelFile model, byte[] mesh, byte[] declaration, string? kind, int length)
        {
            (Mesh, Kind, _data) = (mesh, kind, model.Data);
            (Corners, Indices) = (Get<ushort>(mesh, 0), checked((int)Get<uint>(mesh, 4)));
            // The places are counted from the start of the file, and the data starts behind the tables.
            var tables = length - model.Data.Length;
            var corners = checked((int)Get<uint>(model.Header, 16)) - tables;
            IndexStart = checked((int)Get<uint>(model.Header, 28)) - tables;
            _first = IndexStart + (2 * checked((int)Get<uint>(mesh, 16)));
            _streams = [.. Enumerable.Range(0, 3).Select(s => (corners + checked((int)Get<uint>(mesh, 20 + (4 * s))), (int)mesh[32 + s]))];
            _elements = [.. Enumerable.Range(0, 17).Select(e => declaration.AsMemory(8 * e, 8).ToArray()).TakeWhile(e => e[0] != 255).Select(e => ((int)e[0], (int)e[1], e[2], e[3], e[4]))];
            if (_first < 0 || _first + (2 * Indices) > _data.Length || _elements.Any(e => e.Stream > 2 || SizeOf(e.Type) == 0 || e.Offset + SizeOf(e.Type) > _streams[e.Stream].Stride)
                || _streams.Any(s => s.Stride > 0 && (s.Start < 0 || s.Start + (s.Stride * Corners) > _data.Length))
                || Enumerable.Range(0, Indices).Any(i => IndexAt(i) >= Corners))
                throw new InvalidDataException("its corners are not where they should be");
        }

        public IEnumerable<Vector3> Positions() => Enumerable.Range(0, Corners).Select(c => Vector(c, Position));

        public Vector3 At(int corner) => Vector(corner, Position);

        public Vector3 NormalAt(int corner) => Vector(corner, Normal);

        public IEnumerable<(int A, int B, int C)> Corners3()
        {
            for (var i = 0; i + 2 < Indices; i += 3)
            {
                var (a, b, c) = (IndexAt(i), IndexAt(i + 1), IndexAt(i + 2));
                if (a != b && b != c && a != c)
                    yield return (a, b, c);
            }
        }

        public IEnumerable<Triangle> Triangles() => Corners3().Select(t => new Triangle(At(t.A), At(t.B), At(t.C), NormalAt(t.A), NormalAt(t.B), NormalAt(t.C)));

        /// <summary>The four bones that move a corner the most, which is what every way of writing them has room for.</summary>
        public (string Bone, byte Weight)[] MovedBy(ModelFile model, int corner)
        {
            var (bones, weights) = (Bytes(corner, Need(Bones)).ToArray(), Bytes(corner, Need(Weights)).ToArray());
            var table = Get<ushort>(Mesh, 14);
            var most = bones.Zip(weights).Where(m => m.Second > 0).OrderByDescending(m => m.Second).Take(4).Select(m => (model.BoneIn(table, m.First) ?? string.Empty, m.Second)).ToArray();
            if (most.Length == 0 || most.Any(m => m.Item1.Length == 0))
                return [];
            most[0].Second = (byte)Math.Clamp(255 - most.Skip(1).Sum(m => m.Second), 1, 255);
            return most;
        }

        /// <summary>Above zero when the corners go around the same way as the light says. The game does not draw the back.</summary>
        public int Facing()
            => Triangles().Sum(t => Math.Sign(Vector3.Dot(Vector3.Cross(t.B - t.A, t.C - t.A), t.NormalA + t.NormalB + t.NormalC)));

        /// <summary>
        /// Whatever moved with a bone of the face now moves with the head. The color of the corners is for skin only, and without a place
        /// on the textures no face paint is on it.
        /// </summary>
        public void KeepStill(ModelFile model)
        {
            var head = HeadIn(model);
            var table = Get<ushort>(Mesh, 14);
            var bones = Need(Bones);
            for (var c = 0; c < Corners; c++)
            {
                foreach (ref var bone in Bytes(c, bones))
                {
                    if (model.BoneIn(table, bone)?.StartsWith(FaceBones, StringComparison.Ordinal) == true)
                        bone = head;
                }

                foreach (var color in _elements.Where(e => e.Usage == Color))
                    Bytes(c, color).Fill(255);
                foreach (var place in _elements.Where(e => e.Usage == Texture))
                    Bytes(c, place).Clear();
            }
        }

        public void Hide() => _data.AsSpan(_first, 2 * Indices).Clear();

        public void Become(ModelFile model, Shape shape, bool outside)
        {
            var head = HeadIn(model);
            for (var c = 0; c < shape.Corners.Length; c++)
                Put(c, shape.Corners[c], shape.Normals[c], [(head, 255)]);

            // From the outside this goes around to the left, like the cross product wants it.
            Connect(Enumerable.Range(0, (shape.Corners.Length / shape.Width) - 1).SelectMany(i => Enumerable.Range(i * shape.Width, shape.Width - 1)).SelectMany(j =>
            {
                var (a, b, c, d) = (j, j + 1, j + 1 + shape.Width, j + shape.Width);
                return outside ? (int[])[a, b, c, a, c, d] : [a, c, b, a, d, c];
            }));
        }

        /// <summary>The first triangles of it. The rest was hidden before.</summary>
        public void Connect(IEnumerable<int> corners)
        {
            var at = _first;
            foreach (var corner in corners)
            {
                Set(_data, at, (ushort)corner);
                at += 2;
            }
        }

        /// <summary>Writes a corner anew.</summary>
        /// <param name="moved">The bones by their place in the table of this mesh, four at most.</param>
        public void Put(int c, Vector3 place, Vector3 normal, (byte Bone, byte Weight)[] moved)
        {
            Need(Position);
            Need(Weights);
            Need(Bones);
            Need(Normal);
            var along = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal) is var side && side.LengthSquared() > 1e-4f ? side : Vector3.UnitX);
            foreach (var element in _elements)
            {
                var to = Bytes(c, element);
                to.Clear();
                switch (element.Usage)
                {
                    case Position when element.Number == 0:
                        Write(to, element.Type, new Vector4(place, 1));
                        break;
                    case Normal when element.Number == 0:
                        Write(to, element.Type, new Vector4(normal, element.Type == 8 ? 1 : 0));
                        break;
                    case Tangent or Tangent2:
                        Write(to, element.Type, new Vector4(element.Type == 8 ? (along + Vector3.One) / 2 : along, 1));
                        break;
                    case Weights:
                        for (var i = 0; i < moved.Length; i++)
                            to[i * to.Length / 4] = moved[i].Weight;
                        break;
                    case Bones:
                        to.Fill(moved[0].Bone);
                        // With room for eight, the first four are in every other place.
                        for (var i = 0; i < moved.Length; i++)
                            to[i * to.Length / 4] = moved[i].Bone;
                        break;
                    case Color:
                        to.Fill(255);
                        break;
                }
            }
        }

        private byte HeadIn(ModelFile model)
        {
            var table = Get<ushort>(Mesh, 14);
            var place = model.PlaceOf(Head, [table]);
            return place < 256 && model.BoneIn(table, place) == Head ? (byte)place : throw new InvalidDataException("the bone of the head could not be used");
        }

        private int IndexAt(int i) => Get<ushort>(_data, _first + (2 * i));

        private (int Stream, int Offset, byte Type, byte Usage, byte Number) Need(byte usage)
        {
            var found = _elements.FirstOrDefault(e => e.Usage == usage && e.Number == 0);
            return SizeOf(found.Type) > 0 && found.Usage == usage && (usage is Weights or Bones || Writes(found.Type)) ? found : throw new InvalidDataException("its corners are written in a way that is not known");
        }

        private Span<byte> Bytes(int corner, (int Stream, int Offset, byte Type, byte Usage, byte Number) element)
            => _data.AsSpan(_streams[element.Stream].Start + (corner * _streams[element.Stream].Stride) + element.Offset, SizeOf(element.Type));

        private Vector3 Vector(int corner, byte usage)
        {
            var element = Need(usage);
            var from = Bytes(corner, element);
            if (element.Type is 2 or 3)
                return MemoryMarshal.Read<Vector3>(from);
            var halves = MemoryMarshal.Cast<byte, Half>(from);
            return new Vector3((float)halves[0], (float)halves[1], (float)halves[2]);
        }

        private static bool Writes(byte type) => type is 2 or 3 or 14;

        private static void Write(Span<byte> to, byte type, Vector4 value)
        {
            for (var i = 0; i < 4; i++)
            {
                if (type is 2 or 3 && 4 * (i + 1) <= to.Length)
                    MemoryMarshal.Write(to[(4 * i)..], value[i]);
                else if (type == 14)
                    MemoryMarshal.Write(to[(2 * i)..], (Half)value[i]);
                else if (type == 8)
                    to[i] = (byte)MathF.Round(Math.Clamp(value[i], 0, 1) * 255);
            }
        }

        /// <summary>In bytes, or zero when it is not known.</summary>
        private static int SizeOf(byte type) => type switch { 0 or 5 or 6 or 7 or 8 or 9 or 10 or 13 or 16 => 4, 1 or 14 or 17 => 8, 2 => 12, 3 => 16, _ => 0 };
    }
}
