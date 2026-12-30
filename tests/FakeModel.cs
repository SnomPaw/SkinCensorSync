using System.Text;
using SkinCensorSync;

/// <summary>A model file with the tables of a real one and nonsense in them, since a real one belongs to its author.</summary>
internal static class FakeModel
{
    public const int DataSize = 64;

    private static readonly string[] Materials = ["/mt_c0201b0001_bibo.mtrl", "/mt_c0201e0001_top_a.mtrl", "/mt_c0201b0001_bibopube.mtrl"];

    public static byte[] Make(uint version, bool shared, string second = SkinLayer.Hips)
    {
        ushort[] meshes = [0, 1, 0, 2, 1, 0];
        var strings = new MemoryStream();
        var names = Materials.Select(m =>
        {
            var at = (uint)strings.Position;
            strings.Write(Encoding.UTF8.GetBytes(m + "\0"));
            return at;
        }).ToArray();
        string[] bones = ["a", second, "b"];
        var boneNames = bones.Select(b =>
        {
            var at = (uint)strings.Position;
            strings.Write(Encoding.UTF8.GetBytes(b + "\0"));
            return at;
        }).ToArray();
        while (strings.Length % 4 != 0)
            strings.WriteByte(0);

        var tables = new MemoryStream();
        var to = new BinaryWriter(tables);
        to.Write((ushort)(Materials.Length + bones.Length));
        to.Write((ushort)0);
        to.Write((uint)strings.Length);
        to.Write(strings.ToArray());
        var head = new byte[56];
        foreach (var (at, count) in ((int, int)[])[(4, meshes.Length), (8, 2 * meshes.Length), (10, Materials.Length), (12, bones.Length), (14, 2), (44, 8)])
            BitConverter.TryWriteBytes(head.AsSpan(at), (ushort)count);
        to.Write(head);
        foreach (var (first, count) in ((ushort, ushort)[])[(0, 4), (4, 2), shared ? ((ushort)4, (ushort)2) : ((ushort)6, (ushort)0)])
        {
            var lod = new byte[60];
            BitConverter.TryWriteBytes(lod, first);
            BitConverter.TryWriteBytes(lod.AsSpan(2), count);
            to.Write(lod);
        }

        for (var i = 0; i < meshes.Length; i++)
        {
            var mesh = new byte[36];
            BitConverter.TryWriteBytes(mesh, 100 + i);
            BitConverter.TryWriteBytes(mesh.AsSpan(8), meshes[i]);
            BitConverter.TryWriteBytes(mesh.AsSpan(10), (ushort)(2 * i));
            BitConverter.TryWriteBytes(mesh.AsSpan(12), (ushort)2);
            BitConverter.TryWriteBytes(mesh.AsSpan(14), (ushort)(i == 2 ? 1 : 0));
            to.Write(mesh);
        }

        for (var i = 0; i < 2 * meshes.Length; i++)
            to.Write(Enumerable.Repeat((byte)i, 16).ToArray());
        foreach (var name in names)
            to.Write(name);
        foreach (var name in boneNames)
            to.Write(name);
        ushort[][] tablesOfBones = [[0, 1, 2], [2, 0, 2]];
        if (version == 0x01000005)
        {
            foreach (var table in tablesOfBones)
            {
                foreach (var bone in table)
                    to.Write(bone);
                to.Write(new byte[122]);
                to.Write(table.Length);
            }
        }
        else
        {
            to.Write((ushort[])[2, 3, 3, 3]);
            foreach (var table in tablesOfBones)
                to.Write((ushort[])[.. table, 0]);
        }

        // Which bones the parts use, a gap, and the boxes.
        to.Write(6);
        to.Write(new byte[6]);
        to.Write((byte)5);
        to.Write(new byte[5]);
        for (var i = 0; i < 4 + bones.Length; i++)
            to.Write(Enumerable.Repeat((byte)(90 + i), 32).ToArray());

        var file = new MemoryStream();
        to = new BinaryWriter(file);
        var data = (uint)(68 + (136 * meshes.Length) + tables.Length);
        to.Write(version);
        to.Write((uint)(136 * meshes.Length));
        to.Write((uint)tables.Length);
        to.Write((ushort)meshes.Length);
        to.Write((ushort)Materials.Length);
        to.Write(data);
        to.Write(new byte[48]);
        for (var i = 0; i < meshes.Length; i++)
            to.Write(Enumerable.Repeat((byte)(50 + i), 136).ToArray());
        to.Write(tables.ToArray());
        to.Write(Enumerable.Range(1, DataSize).Select(i => (byte)i).ToArray());
        return file.ToArray();
    }

    public static void Write(this BinaryWriter to, ushort[] numbers)
    {
        foreach (var number in numbers)
            to.Write(number);
    }

    /// <summary>The names of the bones in each table.</summary>
    public static string Bones(byte[] file)
    {
        int Short(int at) => BitConverter.ToUInt16(file, at);
        var strings = 68 + (136 * Short(12)) + 8;
        var head = strings + (int)BitConverter.ToUInt32(file, strings - 4);
        var names = head + 56 + 180 + (36 * Short(head + 4)) + (16 * Short(head + 8)) + (4 * Short(head + 10));
        var tables = names + (4 * Short(head + 12));
        var old = BitConverter.ToUInt32(file, 0) == 0x01000005;
        return string.Join("|", Enumerable.Range(0, Short(head + 14)).Select(t =>
        {
            var from = old ? tables + (132 * t) : tables + (4 * t) + (4 * Short(tables + (4 * t)));
            var count = old ? file[from + 128] : Short(tables + (4 * t) + 2);
            return string.Join(",", Enumerable.Range(0, count).Select(b =>
            {
                var at = strings + (int)BitConverter.ToUInt32(file, names + (4 * Short(from + (2 * b))));
                return Encoding.UTF8.GetString(file, at, Array.IndexOf(file, (byte)0, at) - at);
            }));
        }));
    }

    /// <summary>A shader file with nothing real in it: the settings it has, a program that draws black and one that does not.</summary>
    public static byte[] Shader()
    {
        var file = new MemoryStream();
        var to = new BinaryWriter(file);
        foreach (var id in (uint[])[0xB61D7498, 0xAE4F649C, 0x7801E004])
            to.Write(id);
        for (var i = 0; i < 4; i++)
        {
            to.Write(ColorShader.Settings[i]);
            to.Write((ushort)(304 + (4 * i)));
            to.Write((ushort)4);
        }

        uint[] black = [0x08000036, 0x001020F2, 0, 0x00004002, 0, 0, 0, 0x3F800000];
        foreach (uint[] end in (uint[][])[black, [0x0100003E]])
        {
            var program = new MemoryStream();
            var code = new BinaryWriter(program);
            foreach (var number in (uint[])[0x43425844, 0, 0, 0, 0, 1, (uint)(48 + (4 * end.Length) + 4), 0, 0x04000059, 0x00208E46, 0, 16, .. end, 0x0100003E])
                code.Write(number);
            var made = program.ToArray();
            ColorShader.Checksum(made).CopyTo(made, 4);
            to.Write(made);
        }

        return file.ToArray();
    }

    public static List<(byte[] Program, bool Good, uint Settings)> Programs(byte[] shader)
    {
        var all = new List<(byte[], bool, uint)>();
        for (var at = shader.AsSpan().IndexOf("DXBC"u8); at < shader.Length; at += all[^1].Item1.Length)
        {
            var program = shader[at..(at + BitConverter.ToInt32(shader, at + 24))];
            all.Add((program, ColorShader.Checksum(program).AsSpan().SequenceEqual(program.AsSpan(4, 16)), BitConverter.ToUInt32(program, 44)));
        }

        return all;
    }

    /// <summary>A setting of a material that has only one key and three textures, read from its end.</summary>
    public static float Setting(byte[] material, uint id)
    {
        var start = 16 + 20 + BitConverter.ToUInt16(material, 8) + 4 + 2048;
        var count = BitConverter.ToUInt16(material, start + 4);
        for (var i = 0; i < count; i++)
        {
            var at = start + 12 + 8 + (8 * i);
            if (BitConverter.ToUInt32(material, at) == id)
                return BitConverter.ToSingle(material, start + 12 + 8 + (8 * count) + 36 + BitConverter.ToUInt16(material, at + 4));
        }

        return float.NaN;
    }

    /// <summary>The materials of the meshes in a level of detail, read on its own and not with what is tested.</summary>
    public static string Read(byte[] file, int level)
    {
        int Short(int at) => BitConverter.ToUInt16(file, at);
        var strings = 68 + (136 * Short(12)) + 8;
        var head = strings + (int)BitConverter.ToUInt32(file, strings - 4);
        var lod = head + 56 + (60 * level);
        var meshes = head + 56 + 180;
        var materials = meshes + (36 * Short(head + 4)) + (16 * Short(head + 8));
        return string.Join(",", Enumerable.Range(Short(lod), Short(lod + 2)).Select(m =>
        {
            var at = strings + (int)BitConverter.ToUInt32(file, materials + (4 * Short(meshes + (36 * m) + 8)));
            var name = Encoding.UTF8.GetString(file, at, Array.IndexOf(file, (byte)0, at) - at);
            return SkinLayer.KindOf(name) ?? name["/mt_c0201e0001_".Length..^".mtrl".Length];
        }));
    }
}

/// <summary>A head with sockets for the eyes and an open mouth, a pair of eyes, and a mesh with room for the mask. Nothing of it is real.</summary>
internal static class FakeHead
{
    private static readonly string[] Bones = ["j_f_dago", "j_kao"];

    /// <summary>How far out the skin is at this height and angle.</summary>
    private static float Far(float y, float angle)
    {
        if (y < 1.386f)
            return 0.05f;
        var (x, far) = (0.1f * MathF.Sin(angle), 0.1f - (0.2f * MathF.Pow(y - 1.47f, 2)));
        if (MathF.Abs(y - 1.413f) < 0.0021f && MathF.Abs(x) < 0.02f)
            return far - 0.02f;
        var eye = new System.Numerics.Vector2((MathF.Abs(x) - 0.028f) / 0.016f, (y - 1.465f) / 0.011f).Length();
        return eye < 1 && MathF.Cos(angle) > 0 ? far - (0.012f * (1 - eye)) : far;
    }

    public static byte[] Make(string eyes = "iri_a", int room = 80, bool inside = false)
    {
        List<(string Name, List<(System.Numerics.Vector3 At, byte Bone)> Corners, List<ushort> Indices)> meshes =
        [
            ("fac_a", [], []), (eyes, [], []), ("fac_b", [.. Enumerable.Repeat((System.Numerics.Vector3.One, (byte)0), room * 66)], [.. Enumerable.Repeat((ushort)1, 6 * room * 65)])
        ];
        Sheet(meshes[0], 181, 121, (i, j) => (1.366f + (0.0015f * j), MathF.Tau * i / 180), (y, a) => Far(y, a));
        foreach (var side in (int[])[-1, 1])
            Sheet(meshes[1], 19, 19, (i, j) => (1.446f + (0.04f * j / 18), side * (0.14f + (0.32f * i / 18))), (y, a) => 0.09f);

        const int stride = 28;
        var (vertices, indices, names) = (new MemoryStream(), new MemoryStream(), new MemoryStream());
        var (head, mesh, parts, about) = (new byte[56], new MemoryStream(), new MemoryStream(), new MemoryStream());
        var (toMesh, toPart) = (new BinaryWriter(mesh), new BinaryWriter(parts));
        List<uint> places = [];
        foreach (var name in meshes.Select(m => $"/mt_c0801f0001_{m.Name}.mtrl").Concat(Bones))
        {
            places.Add((uint)names.Position);
            names.Write(Encoding.ASCII.GetBytes(name + "\0"));
        }

        while (names.Length % 4 != 0)
            names.WriteByte(0);
        for (var m = 0; m < meshes.Count; m++)
        {
            var (_, corners, index) = meshes[m];
            foreach (var number in (uint[])[(uint)corners.Count, (uint)index.Count])
                toMesh.Write(number);
            toMesh.Write((ushort[])[(ushort)m, (ushort)m, 1, 0]);
            foreach (var number in (uint[])[(uint)(indices.Position / 2), (uint)vertices.Position, 0, 0])
                toMesh.Write(number);
            toMesh.Write((byte[])[stride, 0, 0, 1]);
            foreach (var number in (uint[])[(uint)(indices.Position / 2), (uint)index.Count, 1, 0])
                toPart.Write(number);

            var to = new BinaryWriter(vertices);
            foreach (var (at, bone) in corners)
            {
                var out1 = System.Numerics.Vector3.Normalize(at with { Y = 0 });
                foreach (var number in (float[])[at.X, at.Y, at.Z])
                    to.Write(number);
                to.Write((byte[])[255, 0, 0, 0, bone, bone, bone, bone]);
                foreach (var number in (float[])[out1.X, out1.Y, out1.Z, 0])
                    to.Write((Half)number);
            }

            foreach (var number in inside ? index.Chunk(3).SelectMany(t => t.Reverse()) : index)
                new BinaryWriter(indices).Write(number);
        }

        // Position, weights, bones and the way the light falls.
        var declaration = new byte[136];
        ((byte[])[0, 0, 2, 0, 0, 0, 0, 0, 0, 12, 8, 1, 0, 0, 0, 0, 0, 16, 5, 2, 0, 0, 0, 0, 0, 20, 14, 3, 0, 0, 0, 0, 255]).CopyTo(declaration, 0);
        foreach (var (at, count) in ((int, int)[])[(4, 3), (8, 3), (10, 3), (12, 2), (14, 1), (44, 2)])
            BitConverter.TryWriteBytes(head.AsSpan(at), (ushort)count);
        var lods = new byte[180];
        BitConverter.TryWriteBytes(lods.AsSpan(2), (ushort)3);

        var tables = new BinaryWriter(about);
        foreach (var number in (uint[])[5, (uint)names.Length])
            tables.Write(number);
        foreach (var part in (byte[][])[names.ToArray(), head, lods, mesh.ToArray(), parts.ToArray()])
            tables.Write(part);
        foreach (var place in places)
            tables.Write(place);
        tables.Write((ushort[])[1, 2, 0, 1]);
        tables.Write(new byte[4 + 1 + (32 * 6)]);

        var file = new MemoryStream();
        var start = (uint)(68 + (3 * 136) + about.Length);
        var all = new BinaryWriter(file);
        foreach (var number in (uint[])[0x01000006, 3 * 136, (uint)about.Length, 3 | (3 << 16), start, 0, 0, start + (uint)vertices.Length, 0, 0, (uint)vertices.Length, 0, 0, (uint)indices.Length, 0, 0, 1])
            all.Write(number);
        foreach (var part in (byte[][])[declaration, declaration, declaration, about.ToArray(), vertices.ToArray(), indices.ToArray()])
            all.Write(part);
        return file.ToArray();

        static void Sheet((string, List<(System.Numerics.Vector3, byte)> Corners, List<ushort> Indices) mesh, int wide, int high, Func<int, int, (float Y, float Angle)> where, Func<float, float, float> far)
        {
            var first = mesh.Corners.Count;
            for (var j = 0; j < high; j++)
            {
                for (var i = 0; i < wide; i++)
                {
                    var (y, angle) = where(i, j);
                    mesh.Corners.Add((new System.Numerics.Vector3(far(y, angle) * MathF.Sin(angle), y, far(y, angle) * MathF.Cos(angle)), (byte)(y < 1.41f ? 0 : 1)));
                    if (i == wide - 1 || j == high - 1)
                        continue;
                    var at = first + (j * wide) + i;
                    foreach (var corner in (int[])[at, at + 1, at + wide + 1, at, at + wide + 1, at + wide])
                        mesh.Indices.Add((ushort)corner);
                }
            }
        }
    }

    /// <summary>
    /// A head with what only the game's own faces have: eyes for far away, a shape key for both levels, the neck, and a point for each
    /// corner. Or how that looks like a modded one.
    /// </summary>
    public static byte[] OfTheGame(byte[] head, bool likeModded)
    {
        int Int(int at) => (int)BitConverter.ToUInt32(head, at);
        var (start, vertices, indices) = (Int(16), Int(40), Int(52));
        var strings = 68 + (3 * 136) + 8;
        var about = strings + Int(strings - 4);
        var (lods, meshes) = (about + 56, about + 56 + 180);
        var parts = meshes + (3 * 36);
        var names = parts + (3 * 16);
        // After the materials, the bones and their table come the list of bones of the parts, a gap and the boxes.
        var shapes = names + (3 * 4) + (2 * 4) + 4 + 4;
        var eyes = head[(meshes + 36)..(meshes + 72)];
        var (corners, triangles) = (BitConverter.ToInt32(eyes, 0), BitConverter.ToInt32(eyes, 4));
        var farCorners = head.AsSpan(start + BitConverter.ToInt32(eyes, 20), 28 * corners).ToArray();
        var farIndices = head.AsSpan(start + vertices + (2 * BitConverter.ToInt32(eyes, 16)), 2 * triangles).ToArray();
        Put(eyes, 10, (ushort)3);
        Put(eyes, 16, 0u);
        Put(eyes, 20, 0u);
        var part = head[(parts + 16)..(parts + 32)];
        Put(part, 0, 0u);

        // One key: it changes two corners of the skin from near, and three of the eyes from far away.
        var (key, keyMeshes, values) = (new byte[16], new byte[24], new byte[20]);
        foreach (var (at, value) in ((int, ushort)[])[(6, 1), (8, 2), (10, 1), (12, 1)])
            Put(key, at, value);
        foreach (var (at, value) in ((int, uint)[])[(4, 2), (12, 0), (16, 3), (20, 2)])
            Put(keyMeshes, at, value);
        foreach (var (at, value) in ((int, ushort)[])[(0, 4), (2, 9), (4, 7), (6, 8), (8, 1), (10, 2)])
            Put(values, at, value);

        var everyone = Enumerable.Range(0, 3).Sum(m => Int(meshes + (36 * m))) + corners;
        var newHead = head[about..lods];
        foreach (var (at, count) in ((int, int)[])[(4, likeModded ? 3 : 4), (8, likeModded ? 3 : 4), (16, 1), (18, likeModded ? 1 : 2), (20, likeModded ? 2 : 5), (48, likeModded ? 0 : everyone)])
            Put(newHead, at, (ushort)count);
        newHead[22] = (byte)(likeModded ? 1 : 3);
        newHead[43] = 1;

        var tables = new MemoryStream();
        foreach (var piece in (byte[][])
                 [
                     head[(strings - 8)..about], newHead, new byte[180], head[meshes..parts], likeModded ? [] : eyes, head[parts..names], likeModded ? [] : part, head[names..shapes],
                     key, likeModded ? keyMeshes[..12] : keyMeshes, likeModded ? values[..8] : values, head[shapes..(shapes + 4)],
                     Enumerable.Repeat((byte)0x77, 32).ToArray(), likeModded ? [] : Enumerable.Repeat((byte)0x55, 16 * everyone).ToArray(), head[(shapes + 4)..start]
                 ])
            tables.Write(piece);
        var all = tables.ToArray();
        var count1 = likeModded ? 3 : 4;
        var from = (uint)(68 + (136 * count1) + all.Length);
        var ofLods = about - (strings - 8) + 56;
        var (nearEnd, farEnd) = (from + (uint)(vertices + indices), from + (uint)(vertices + indices + farCorners.Length));
        Lod(0, 0, 3, likeModded ? 0f : 46f, likeModded ? 100f : 46f, from, from + (uint)vertices, vertices, indices);
        if (likeModded)
            Put(all, ofLods + (2 * 60) + 2, (ushort)0);
        else
            Lod(1, 3, 1, 152f, 152f, nearEnd, farEnd, farCorners.Length, farIndices.Length);
        if (likeModded)
        {
            // What the key changes does not count anymore for the other levels.
            var at = all.AsSpan().IndexOf(key);
            foreach (var number in (int[])[6, 8, 12, 14])
                Put(all, at + number, (ushort)0);
        }

        var top = head[..68];
        Put(top, 4, (uint)(136 * count1));
        Put(top, 8, (uint)all.Length);
        Put(top, 12, (ushort)count1);
        top[64] = (byte)(likeModded ? 1 : 3);
        uint[] places = likeModded ? [from, nearEnd, nearEnd, from + (uint)vertices, nearEnd, nearEnd, (uint)vertices, 0, 0, (uint)indices, 0, 0]
            : [from, nearEnd, farEnd + (uint)farIndices.Length, from + (uint)vertices, farEnd, farEnd + (uint)farIndices.Length, (uint)vertices, (uint)farCorners.Length, 0, (uint)indices, (uint)farIndices.Length, 0];
        for (var i = 0; i < places.Length; i++)
            Put(top, 16 + (4 * i), places[i]);
        return [.. top, .. head[68..(68 + (3 * 136))], .. likeModded ? [] : head[68..(68 + 136)], .. all, .. head[start..], .. likeModded ? [] : farCorners, .. likeModded ? [] : farIndices];

        void Lod(int level, ushort first, ushort count, float a, float b, uint corner, uint index, int size, int sizeOfIndices)
        {
            var at = ofLods + (60 * level);
            Put(all, at, first);
            Put(all, at + 2, count);
            Put(all, at + 4, a);
            Put(all, at + 8, b);
            Put(all, at + 32, index);
            Put(all, at + 44, (uint)size);
            Put(all, at + 48, (uint)sizeOfIndices);
            Put(all, at + 52, corner);
            Put(all, at + 56, index);
        }

        static void Put<T>(byte[] to, int at, T value) where T : unmanaged => System.Runtime.InteropServices.MemoryMarshal.Write(to.AsSpan(at), in value);
    }

    /// <summary>A mesh of it, read on its own and not with what is tested.</summary>
    /// <param name="Groove">How much farther out the lips are than what is between them.</param>
    /// <param name="Least">How far the least of the inner corners is in front of the skin.</param>
    public sealed record Found(string Material, int Triangles, string Bones, float Groove, bool Out, float Least);

    public static System.Numerics.Vector3[] Places(byte[] file, int number)
    {
        int Int(int at) => (int)BitConverter.ToUInt32(file, at);
        var strings = 68 + (3 * 136) + 8;
        var mesh = strings + Int(strings - 4) + 56 + 180 + (36 * number);
        var used = Enumerable.Range(0, Int(mesh + 4) / 3).Select(t => Enumerable.Range(0, 3).Select(c => (int)BitConverter.ToUInt16(file, Int(28) + (2 * Int(mesh + 16)) + (6 * t) + (2 * c))).ToArray());
        return [.. used.Where(t => t.Distinct().Count() == 3).SelectMany(t => t).Distinct().Select(c => Int(16) + Int(mesh + 20) + (28 * c)).Select(at => new System.Numerics.Vector3(BitConverter.ToSingle(file, at), BitConverter.ToSingle(file, at + 4), BitConverter.ToSingle(file, at + 8)))];
    }

    public static Found Read(byte[] file, int number)
    {
        int Short(int at) => BitConverter.ToUInt16(file, at);
        int Int(int at) => (int)BitConverter.ToUInt32(file, at);
        System.Numerics.Vector3 Three(int at) => new(BitConverter.ToSingle(file, at), BitConverter.ToSingle(file, at + 4), BitConverter.ToSingle(file, at + 8));
        var strings = 68 + (3 * 136) + 8;
        string Name(int at) => Encoding.ASCII.GetString(file, strings + at, Array.IndexOf(file, (byte)0, strings + at) - strings - at);
        var head = strings + Int(strings - 4);
        var mesh = head + 56 + 180 + (36 * number);
        var materials = head + 56 + 180 + (36 * 3) + (16 * 3);
        var bones = materials + (4 * Short(head + 10));
        var table = bones + (4 * Short(head + 12)) + 4;
        var (corners, indices) = (Int(16) + Int(mesh + 20), Int(28) + (2 * Int(mesh + 16)));
        var triangles = Enumerable.Range(0, Int(mesh + 4) / 3).Select(t => Enumerable.Range(0, 3).Select(c => Short(indices + (6 * t) + (2 * c))).ToArray()).Where(t => t.Distinct().Count() == 3).ToArray();
        var used = triangles.SelectMany(t => t).Distinct().ToArray();
        System.Numerics.Vector3 At(int corner) => Three(corners + (28 * corner));
        float Out(System.Numerics.Vector3 p) => new System.Numerics.Vector2(p.X, p.Z).Length();
        var middle = used.Select(At).Where(p => MathF.Abs(p.X) < 0.008f && p.Z > 0 && p.Y is > 1.403f and < 1.423f).Select(Out).ToArray();
        return new Found(Name(Int(materials + (4 * Short(mesh + 8)))), triangles.Length,
            string.Join(",", used.Select(c => Name(Int(bones + (4 * Short(table + (2 * file[corners + (28 * c) + 16])))))).Distinct().Order(StringComparer.Ordinal)),
            middle.Length == 0 ? 0 : middle.Max() - middle.Min(),
            triangles.Sum(t => Math.Sign(System.Numerics.Vector3.Dot(System.Numerics.Vector3.Cross(At(t[1]) - At(t[0]), At(t[2]) - At(t[0])), At(t[0]) with { Y = 0 }))) > 0,
            used.Select(At).Where(p => p.Y is > 1.4f and < 1.49f && MathF.Abs(p.X) < 0.02f).Select(p => Out(p) - Far(p.Y, MathF.Atan2(p.X, p.Z))).DefaultIfEmpty().Min());
    }
}

internal sealed class FakeGame : ICoverGame
{
    public const string Top = "chara/x_top.mdl";
    public const string Legs = "chara/x_dwn.mdl";

    private readonly string _folder = Path.Combine(Directory.CreateTempSubdirectory().FullName, "layer");
    public readonly string Other = Path.Combine(Path.GetTempPath(), "glass.shpk");

    /// <summary>What comes with the plugin.</summary>
    public Func<byte[]> Own = FakeModel.Shader;
    public readonly Dictionary<string, byte[]> Files = new() { [Top] = FakeModel.Make(0x01000006, false) };
    public IReadOnlyList<WornModel> Wear = [Worn(Top, "Body")];
    public Guid Whose = new(1, 2, 3, new byte[8]);
    public bool Changed;

    /// <summary>The layer is never on this one, however often it is redrawn.</summary>
    public string? NeverLoads;

    public readonly Dictionary<string, string> Swapped = [];

    /// <summary>What is drawn on you has the layer only when that was on while it was loaded.</summary>
    private readonly Dictionary<string, (bool Covered, bool Plain)> _loaded = [];

    /// <summary>How often something was looked at that showed bare skin, although it should be covered.</summary>
    public int Bare;

    public Dictionary<string, string>? On;
    /// <summary>The shader without the layer: the one of the game, or that of a mod.</summary>
    public string Glass = CensorMaterial.Shader;
    public int Redraws;

    /// <summary>Frames in which the layer was off although it had been on.</summary>
    public int Gaps;

    private bool _wasOn;

    public string? NotNow { get; set; }

    public static string Material(string kind) => $"chara/human/c0201/obj/body/b0001/material/v0001/mt_c0201b0001_{kind}.mtrl";
    public static WornModel Worn(string path, string part) => new(part, path, [Material("bibo")], false, null);

    public void Frame()
    {
        Gaps += _wasOn && On is null ? 1 : 0;
        _wasOn |= On is not null;
    }

    IReadOnlyList<WornModel> ICoverGame.Worn()
    {
        foreach (var gone in _loaded.Keys.Except(Wear.Select(w => w.GamePath)).ToArray())
            _loaded.Remove(gone);
        foreach (var model in Wear)
            _loaded.TryAdd(model.GamePath, Load(model));
        var worn = Wear.Select(w => w with { Covered = _loaded[w.GamePath].Covered, Plain = _loaded[w.GamePath].Plain }).ToArray();
        Bare += worn.Count(w => !w.Covered && !w.Plain && !w.IsFace);
        return worn;
    }

    /// <summary>The skin of a model is what its file asks for, so a stand-in only shows when that has the usual name.</summary>
    private (bool Covered, bool Plain) Load(WornModel model)
    {
        if (On is null || NeverLoads == model.GamePath)
            return default;
        if (On.TryGetValue(model.GamePath, out var file))
            return (File.ReadAllBytes(file).AsSpan().IndexOf("censorlayer"u8) >= 0, false);
        var skins = model.Skins.Concat(model.Own).Select(s => On.GetValueOrDefault(s, string.Empty)).ToArray();
        return (skins.All(s => s.Length > 0 && !s.EndsWith(WornSkin.PlainEnding)), skins.All(s => s.EndsWith(WornSkin.PlainEnding)));
    }

    public bool TakeChanged() => Changed && !(Changed = false);
    public Guid Collection() => Whose;
    public string Resolve(string gamePath) => On?.GetValueOrDefault(gamePath) ?? (gamePath == CensorMaterial.Shader ? Glass : Swapped.GetValueOrDefault(gamePath, gamePath));
    public byte[]? Read(string path) => Files.GetValueOrDefault(path) ?? (File.Exists(path) ? File.ReadAllBytes(path) : null);
    public string Folder() => _folder;

    public byte[] Shader() => Own();
    public void PutOn(Guid collection, Dictionary<string, string> files) => On = On is null ? files : throw new InvalidOperationException("two at once");
    public void TakeOff(Guid collection) => On = null;
    public void Redraw()
    {
        Redraws++;
        _loaded.Clear();
    }
}
