using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// A made-up body: a sheet in front and one behind, with the bones of a real one. It has two levels of detail and a shape key, and only a
/// few numbers are more than nonsense.
/// </summary>
internal static class FakeBody
{
    private static readonly string[] Bones = ["j_kosi", "j_sebo_b", "j_mune_l", "j_mune_r", "j_asi_a_l", "j_asi_a_r", "j_asi_d_l", "j_asi_d_r"];
    private const int Wide = 33, High = 31, Stride = 20;

    /// <param name="chest">Whether the chest has bones.</param>
    /// <param name="weights">How the weights are written: 8 like mods, or 5 like the game.</param>
    /// <param name="bare">Without it nothing is drawn with the material of the skin.</param>
    /// <param name="hangs">With something in the middle in front that hangs lower than where the legs meet, and has a bone.</param>
    /// <param name="empty">With a mesh of skin that has nothing in it, and no clothes.</param>
    /// <param name="low">Where it starts. With a high one it has no legs.</param>
    public static byte[] Make(bool chest = true, float low = 0.85f, byte weights = 8, bool bare = true, bool hangs = false, bool empty = false)
    {
        var names = new MemoryStream();
        uint Name(string name)
        {
            var at = (uint)names.Position;
            names.Write(Encoding.UTF8.GetBytes(name + "\0"));
            return at;
        }

        uint[] materials = [Name("/mt_c0201b0001_bibo.mtrl"), Name("/mt_c0201e0001_top_a.mtrl")];
        var bones = Bones.Select(b => Name(hangs && b == "j_asi_d_r" ? "iv_ochinko_a" : b)).ToArray();
        var key = Name("shp_x");
        while (names.Length % 4 != 0)
            names.WriteByte(0);

        var (near, triangles) = Sheets(chest, low, hangs);
        var (vertices, indices) = (new MemoryStream(), new MemoryStream());
        var meshes = new MemoryStream();
        var parts = new MemoryStream();
        var levels = new List<(int Vertices, int Indices)>();
        for (var level = 0; level < 2; level++)
        {
            var (v, i) = ((int)vertices.Length, (int)indices.Length);
            // The clothes first, so the skin does not start at zero.
            foreach (var (material, some) in ((ushort, ushort[])[])[empty ? ((ushort)0, []) : ((ushort)1, triangles[..30]), (0, level == 0 ? triangles : triangles[..(triangles.Length / 2 / 6 * 6)])])
            {
                while ((indices.Length - i) % 16 != 0)
                    indices.WriteByte(0);
                var first = (uint)(indices.Length - i) / 2;
                var mesh = new byte[36];
                Put(mesh, 0, (ushort)(some.Length == 0 ? 0 : near.Length / Stride));
                Put(mesh, 4, (uint)some.Length);
                Put(mesh, 8, bare ? material : (ushort)1);
                Put(mesh, 10, (ushort)(parts.Length / 16));
                Put(mesh, 12, (ushort)2);
                Put(mesh, 16, first);
                Put(mesh, 20, (uint)(vertices.Length - v));
                (mesh[32], mesh[35]) = (Stride, 1);
                meshes.Write(mesh);
                var half = some.Length / 2 / 3 * 3;
                foreach (var (from, count, mask) in ((int, int, uint)[])[(0, half, 0), (half, some.Length - half, 1)])
                {
                    var part = new byte[16];
                    Put(part, 0, first + (uint)from);
                    Put(part, 4, (uint)count);
                    Put(part, 8, mask);
                    parts.Write(part);
                }

                vertices.Write(near);
                indices.Write(MemoryMarshal.AsBytes<ushort>(some));
            }

            levels.Add(((int)vertices.Length - v, (int)indices.Length - i));
        }

        // The key changes the first corner of every tenth triangle of the skin that is seen from near.
        var changed = Enumerable.Range(0, triangles.Length / 30).Select(t => (ushort)(30 * t)).ToArray();
        var skin = meshes.ToArray()[36..72];
        var head = new byte[56];
        foreach (var (at, count) in ((int, int)[])[(4, 4), (8, 8), (10, 2), (12, Bones.Length), (14, 1), (16, 1), (18, 1), (20, changed.Length), (44, Bones.Length)])
            Put(head, at, (ushort)count);
        head[22] = 2;

        var tables = new MemoryStream();
        var to = new BinaryWriter(tables);
        to.Write((ushort)(3 + Bones.Length));
        to.Write((ushort)0);
        to.Write((uint)names.Length);
        to.Write(names.ToArray());
        to.Write(head);
        var lods = tables.Position;
        to.Write(new byte[180]);
        to.Write(meshes.ToArray());
        to.Write(parts.ToArray());
        foreach (var name in (uint[])[.. materials, .. bones])
            to.Write(name);
        to.Write((ushort)1);
        to.Write((ushort)Bones.Length);
        to.Write(Enumerable.Range(0, Bones.Length).Select(b => (ushort)b).ToArray());
        to.Write(key);
        to.Write((ushort[])[0, 0, 0, 1, 0, 0]);
        to.Write(BitConverter.ToUInt32(skin, 16));
        to.Write((uint)changed.Length);
        to.Write(0u);
        foreach (var at in changed)
            to.Write((ushort[])[at, (ushort)(near.Length / Stride - 1)]);
        to.Write(0u);
        to.Write((byte)0);
        for (var i = 0; i < 4 + Bones.Length; i++)
            to.Write(Enumerable.Repeat((byte)(90 + i), 32).ToArray());

        var all = tables.ToArray();
        var top = new byte[68];
        Put(top, 0, 0x01000006u);
        Put(top, 4, 4 * 136u);
        Put(top, 8, (uint)all.Length);
        Put(top, 12, (ushort)4);
        Put(top, 14, (ushort)2);
        top[64] = 2;
        var data = new MemoryStream();
        var place = (uint)(68 + (4 * 136) + all.Length);
        for (var level = 0; level < 2; level++)
        {
            var (v, i) = (levels.Take(level).Sum(l => l.Vertices), levels.Take(level).Sum(l => l.Indices));
            var (vs, size) = levels[level];
            var lod = (int)lods + (60 * level);
            Put(all, lod, (ushort)(2 * level));
            Put(all, lod + 2, (ushort)2);
            foreach (var (at, value) in ((int, uint)[])[(16 + (4 * level), place), (28 + (4 * level), place + (uint)vs), (40 + (4 * level), (uint)vs), (52 + (4 * level), (uint)size)])
                Put(top, at, value);
            foreach (var (at, value) in ((int, uint)[])[(32, place + (uint)vs), (44, (uint)vs), (48, (uint)size), (52, place), (56, place + (uint)vs)])
                Put(all, lod + at, value);
            data.Write(vertices.ToArray(), v, vs);
            data.Write(indices.ToArray(), i, size);
            place += (uint)(vs + size);
        }

        var declaration = Enumerable.Repeat((byte)255, 136).ToArray();
        ((byte[])[0, 0, 2, 0, 0, 0, 0, 0, 0, 12, weights, 1, 0, 0, 0, 0, 0, 16, 5, 2, 0, 0, 0, 0]).CopyTo(declaration, 0);
        return [.. top, .. declaration, .. declaration, .. declaration, .. declaration, .. all, .. data.ToArray()];
    }

    /// <summary>The corners, 32 cm wide and 60 cm high, and the triangles between them.</summary>
    private static (byte[] Corners, ushort[] Triangles) Sheets(bool chest, float low, bool hangs)
    {
        var (corners, triangles) = (new MemoryStream(), new List<ushort>());
        for (var side = 0; side < 2; side++)
        {
            for (var i = 0; i < High; i++)
            {
                for (var j = 0; j < Wide; j++)
                {
                    var at = new Vector3((j - 16) / 100f, low + (0.02f * i), side == 0 ? 0.1f : -0.1f);
                    var male = hangs && side == 0 && MathF.Abs(at.X) < 0.025f && at.Y > low + 0.01f && at.Y < low + 0.05f;
                    corners.Write(MemoryMarshal.AsBytes<Vector3>(new[] { male ? at - new Vector3(0, 0.05f, 0) : at }));
                    var leg = at.X < 0 ? 5 : 4;
                    (byte Weight, byte Bone)[] moved = male ? [(130, 7), (125, 0)] : at.Y < 0.4f ? [(255, 6)] : at.Y < 1 ? [(180, 0), (75, (byte)leg)]
                        : chest && side == 0 && at.Y is > 1.16f and < 1.33f && MathF.Abs(at.X) is > 0.015f and < 0.115f ? [(200, (byte)(at.X < 0 ? 3 : 2)), (55, 1)] : [(255, 1), (0, 0)];
                    if (moved.Length < 2)
                        moved = [moved[0], (0, 0)];
                    corners.Write([moved[0].Weight, moved[1].Weight, 0, 0, moved[0].Bone, moved[1].Bone, 0, 0]);
                    if (i == High - 1 || j == Wide - 1)
                        continue;
                    var c = (side * Wide * High) + (i * Wide) + j;
                    triangles.AddRange([(ushort)c, (ushort)(c + 1), (ushort)(c + Wide), (ushort)(c + 1), (ushort)(c + Wide + 1), (ushort)(c + Wide)]);
                }
            }
        }

        return (corners.ToArray(), [.. triangles]);
    }

    /// <summary>
    /// The triangles of a mesh and where they are, and what they become with the shape key, read on its own and not with what is tested.
    /// </summary>
    public static (string Material, Vector3[] Middles, string[] Triangles, string[] WithKey, Vector3[] Places, Vector3[] KeyPlaces) Read(byte[] file, int level, int number)
    {
        int Int(int at) => (int)BitConverter.ToUInt32(file, at);
        int Short(int at) => BitConverter.ToUInt16(file, at);
        var strings = 68 + Int(4) + 8;
        var head = strings + Int(strings - 4);
        var (lods, meshes) = (head + 56, head + 56 + 180);
        var mesh = meshes + (36 * (Short(lods + (60 * level)) + number));
        var parts = meshes + (36 * Short(head + 4));
        var materials = parts + (16 * Short(head + 8));
        var table = materials + (4 * Short(head + 10)) + (4 * Short(head + 12));
        var keys = table + (4 * Short(head + 14)) + (2 * Short(head + 44));
        var (first, count, indices, corners) = (Int(mesh + 16), Int(mesh + 4), Int(28 + (4 * level)), Int(16 + (4 * level)) + Int(mesh + 20));
        // Its parts have all of its triangles, one after the other.
        var next = first;
        for (var p = Short(mesh + 10); p < Short(mesh + 10) + Short(mesh + 12); p++)
        {
            if (Int(parts + (16 * p)) != next)
                throw new InvalidDataException("a part starts somewhere else");
            next += Int(parts + (16 * p) + 4);
        }

        if (next != first + count || (2 * next) > Int(52 + (4 * level)) || indices + (2 * next) > file.Length || first % 8 != 0)
            throw new InvalidDataException("the triangles are not where they should be");

        var used = Enumerable.Range(0, count).Select(i => Short(indices + (2 * (first + i)))).ToArray();
        var withKey = used.ToArray();
        var (keyMeshes, values) = (keys + (16 * Short(head + 16)), keys + (16 * Short(head + 16)) + (12 * Short(head + 18)));
        for (var m = Short(keys + 4 + (2 * level)); m < Short(keys + 4 + (2 * level)) + Short(keys + 10 + (2 * level)); m++)
        {
            for (var v = 0; Int(keyMeshes + (12 * m)) == first && v < Int(keyMeshes + (12 * m) + 4); v++)
                withKey[Short(values + (4 * (Int(keyMeshes + (12 * m) + 8) + v)))] = Short(values + (4 * (Int(keyMeshes + (12 * m) + 8) + v)) + 2);
        }

        Vector3 At(int c) => new(BitConverter.ToSingle(file, corners + (Stride * c)), BitConverter.ToSingle(file, corners + (Stride * c) + 4), BitConverter.ToSingle(file, corners + (Stride * c) + 8));
        var name = strings + Int(materials + (4 * Short(mesh + 8)));
        return (Encoding.UTF8.GetString(file, name, Array.IndexOf(file, (byte)0, name) - name),
            [.. used.Chunk(3).Select(t => (At(t[0]) + At(t[1]) + At(t[2])) / 3)], [.. used.Chunk(3).Select(t => string.Join(',', t))], [.. withKey.Chunk(3).Select(t => string.Join(',', t))],
            [.. used.Select(At)], [.. withKey.Select(At)]);
    }

    /// <summary>
    /// How far a layer is from where it should be with the shape key, at most. Each of its corners lies on a triangle of the skin, and has to
    /// move along with that one.
    /// </summary>
    public static float Off(Vector3[] skin, Vector3[] skinWithKey, Vector3[] layer, Vector3[] layerWithKey)
    {
        var worst = 0f;
        for (var t = 0; t < layer.Length; t += 3)
        {
            var best = float.MaxValue;
            for (var s = 0; s < skin.Length && best > 1e-4f; s += 3)
            {
                var (a, b, c) = (skin[s], skin[s + 1], skin[s + 2]);
                var all = Vector3.Cross(b - a, c - a);
                var off = 0f;
                for (var i = t; i < t + 3; i++)
                {
                    var p = layer[i];
                    float Share(Vector3 x, Vector3 y) => Vector3.Dot(Vector3.Cross(x - p, y - p), all) / all.LengthSquared();
                    var (ofA, ofB, ofC) = (Share(b, c), Share(c, a), Share(a, b));
                    off = MathF.Max(off, MathF.Min(ofA, MathF.Min(ofB, ofC)) < -0.001f || MathF.Abs(p.Z - a.Z) > 1e-4f ? float.MaxValue
                        : Vector3.Distance((skinWithKey[s] * ofA) + (skinWithKey[s + 1] * ofB) + (skinWithKey[s + 2] * ofC), layerWithKey[i]));
                }

                best = MathF.Min(best, off);
            }

            worst = MathF.Max(worst, best);
        }

        return worst;
    }

    /// <summary>How much skin that is.</summary>
    public static float Area(Vector3[] places) => places.Chunk(3).Sum(t => Vector3.Cross(t[1] - t[0], t[2] - t[0]).Length() / 2);

    private static void Put<T>(byte[] to, int at, T value) where T : unmanaged => MemoryMarshal.Write(to.AsSpan(at), in value);
}
