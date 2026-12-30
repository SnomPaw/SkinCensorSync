using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace SkinCensorSync;

/// <summary>The tables of a model. Those that nothing here has to change stay as they are.</summary>
internal sealed class ModelFile
{
    private const int HeaderSize = 68;
    private const int DeclarationSize = 136;
    private const int HeadSize = 56;
    private const int LodSize = 60;
    private const int MeshSize = 36;
    private const int SubmeshSize = 16;

    /// <summary>The old format has room for 64, and in the new one the faces of the game have 66.</summary>
    private const int MostBones = 64, MostBonesNow = 128;

    public readonly byte[] Header;
    public readonly List<byte[]> Declarations;
    public ushort StringCount;
    public readonly List<byte> Strings;
    public readonly byte[] Head;
    public readonly List<byte[]> Lods;
    public readonly List<byte[]> Meshes;
    public readonly List<byte[]> Submeshes;
    public readonly List<uint> Materials;
    public byte[] Data { get; private set; }

    /// <summary>Where the data started in the file that was read. Its places are counted from the start of the file.</summary>
    public int Start { get; }

    private readonly List<uint> _bones;

    /// <summary>For each table the bones of its meshes, by their place in <see cref="_bones"/>. Null when they are not understood.</summary>
    private readonly List<List<ushort>>? _tables;

    /// <summary>The tables of the bones as they were, for when they are not understood.</summary>
    private readonly byte[] _rawTables;

    private byte[] _shapes;

    /// <summary>Where the points for the corners start in <see cref="_shapes"/>.</summary>
    private int _points;

    private readonly List<byte[]> _boxes;
    private readonly bool _old;
    private readonly byte[] _elements;
    private readonly byte[] _attributes;
    private readonly byte[] _shadowParts;
    private readonly ushort _afterCount;
    private readonly byte[] _source;
    private int _at;

    public ModelFile(byte[] data)
    {
        _source = data;
        Header = Take(HeaderSize);
        var version = Get<uint>(Header, 0);
        if (version is not (0x01000005 or 0x01000006))
            throw new InvalidDataException($"its version {version:X} is not known");

        var end = checked(HeaderSize + (int)Get<uint>(Header, 4) + (int)Get<uint>(Header, 8));
        Declarations = Many(Get<ushort>(Header, 12), DeclarationSize);
        var strings = Take(8);
        (StringCount, _afterCount) = (Get<ushort>(strings, 0), Get<ushort>(strings, 2));
        Strings = [.. Take(checked((int)Get<uint>(strings, 4)))];
        Head = Take(HeadSize);
        if ((Head[27] & 0x10) != 0)
            throw new InvalidDataException("it has extra levels of detail, which are not known yet");

        _elements = Take(32 * Get<ushort>(Head, 24));
        Lods = Many(3, LodSize);
        Meshes = Many(Get<ushort>(Head, 4), MeshSize);
        _attributes = Take((4 * Get<ushort>(Head, 6)) + (20 * Head[26]));
        Submeshes = Many(Get<ushort>(Head, 8), SubmeshSize);
        _shadowParts = Take(12 * Get<ushort>(Head, 38));
        Materials = [.. Many(Get<ushort>(Head, 10), 4).Select(m => Get<uint>(m, 0))];
        if (end < _at || end > data.Length || Declarations.Count != Meshes.Count)
            throw new InvalidDataException("its tables do not fit together");

        _old = version == 0x01000005;
        _bones = [.. Many(Get<ushort>(Head, 12), 4).Select(b => Get<uint>(b, 0))];
        _rawTables = Take(_old ? 132 * Get<ushort>(Head, 14) : (4 * Get<ushort>(Head, 14)) + (2 * Get<ushort>(Head, 44)));
        _tables = ReadTables();
        if (_tables is not null && !WriteTables(_tables).AsSpan().SequenceEqual(_rawTables))
            _tables = null;

        // Shape keys, which bones the parts use, the neck, and a point for each corner that only the game's own faces have. The boxes
        // around the bones are at the end, after four of the model.
        var from = _at;
        Skip(ShapeSize);
        Skip(4 + (_at + 4 <= end ? checked((int)Get<uint>(data, _at)) : 0));
        Skip(32 * Head[43]);
        _points = _at - from;
        Skip(16 * Get<ushort>(Head, 48));
        Skip(1 + (_at < end ? data[_at] : 0));
        if (end - _at != 32 * (4 + _bones.Count))
            (_tables, _at) = (null, end);
        _shapes = data[from.._at];
        _boxes = Many((end - _at) / 32, 32);
        Start = _at;
        Data = Take(data.Length - _at);
    }

    public uint AddName(string name)
    {
        var at = (uint)Strings.Count;
        Strings.AddRange(Encoding.UTF8.GetBytes(name));
        do
            Strings.Add(0);
        while (Strings.Count % 4 != 0);
        StringCount++;
        return at;
    }

    /// <summary>
    /// Where a bone is, in the same place in all of these tables, so one material is enough for them: a face has seven, and the
    /// game takes no more than ten materials. When it is not in the same place yet, every table is filled up with it to the end of
    /// the longest one, so nothing changes for the corners. If that cannot be done it is the first one, as if nobody had chosen.
    /// </summary>
    public int PlaceOf(string name, IReadOnlyList<int> tables)
    {
        if (_tables is null || tables.Any(t => t >= _tables.Count))
            return 0;

        var bone = _bones.FindIndex(b => NameAt(b) == name);
        var places = tables.Select(t => bone < 0 ? -1 : _tables[t].IndexOf((ushort)bone)).Distinct().ToArray();
        if (places is [>= 0 and var there])
            return there;

        var place = tables.Max(t => _tables[t].Count);
        if (place >= (_old ? MostBones : MostBonesNow))
            return 0;

        if (bone < 0)
        {
            bone = _bones.Count;
            _bones.Add(AddName(name));
            _boxes.Add(_boxes[^1]);
            Set(Head, 12, (ushort)_bones.Count);
        }

        foreach (var bones in tables.Select(t => _tables[t]))
        {
            while (bones.Count <= place)
                bones.Add((ushort)bone);
        }

        return place;
    }

    /// <summary>Whether the bones are those of another model, with nothing but new ones at the end.</summary>
    /// <param name="shapes">Whether the shape keys are the same too.</param>
    public bool SameBonesAs(ModelFile old, bool shapes = true)
    {
        if ((shapes && !_shapes.AsSpan().SequenceEqual(old._shapes)) || !_bones.Take(old._bones.Count).SequenceEqual(old._bones)
            || !_boxes.Take(old._boxes.Count).Select(Convert.ToHexString).SequenceEqual(old._boxes.Select(Convert.ToHexString)))
            return false;
        if (_tables is null || old._tables is null)
            return _tables == old._tables && _rawTables.AsSpan().SequenceEqual(old._rawTables);
        return _tables.Count == old._tables.Count && _boxes.Count == _bones.Count + 4
                                                  && _tables.Zip(old._tables).All(t => t.First.Take(t.Second.Count).SequenceEqual(t.Second) && t.First.All(b => b < _bones.Count));
    }

    private List<List<ushort>>? ReadTables()
    {
        var tables = new List<List<ushort>>();
        for (var i = 0; i < Get<ushort>(Head, 14); i++)
        {
            var from = _old ? 132 * i : (4 * i) + (4 * Get<ushort>(_rawTables, 4 * i));
            int count = _old ? _rawTables[from + 128] : Get<ushort>(_rawTables, (4 * i) + 2);
            if (from + (2 * count) > _rawTables.Length || (_old && count > 64))
                return null;
            tables.Add([.. MemoryMarshal.Cast<byte, ushort>(_rawTables.AsSpan(from, 2 * count))]);
        }

        return tables;
    }

    private byte[] WriteTables(List<List<ushort>> tables)
    {
        var raw = new byte[_old ? 132 * tables.Count : (4 * tables.Count) + tables.Sum(t => 2 * (t.Count + (t.Count % 2)))];
        var at = _old ? 0 : 4 * tables.Count;
        for (var i = 0; i < tables.Count; i++)
        {
            var bones = CollectionsMarshal.AsSpan(tables[i]);
            MemoryMarshal.AsBytes(bones).CopyTo(raw.AsSpan(at));
            if (_old)
            {
                raw[at + 128] = (byte)bones.Length;
                at += 132;
                continue;
            }

            Set(raw, 4 * i, (ushort)((at - (4 * i)) / 4));
            Set(raw, (4 * i) + 2, (ushort)bones.Length);
            at += 2 * (bones.Length + (bones.Length % 2));
        }

        return raw;
    }

    public string NameAt(uint at)
    {
        var end = at < Strings.Count ? Strings.IndexOf(0, (int)at) : -1;
        return end < 0 ? throw new InvalidDataException("a name in it is missing") : Encoding.UTF8.GetString([.. Strings[(int)at..end]]);
    }

    public string MaterialOf(byte[] mesh)
        => Get<ushort>(mesh, 8) is var material && material < Materials.Count ? NameAt(Materials[material]) : string.Empty;

    /// <summary>Writes it after the tables were changed. Everything behind them is further back in the file then.</summary>
    /// <param name="length">How long the file was.</param>
    public byte[] Finish(int length)
    {
        var before = length - Data.Length;
        var grown = (uint)(Write().Length - length);
        for (var at = 16; at < 40; at += 4)
            Move(Header, at);
        foreach (var lod in Lods)
        {
            foreach (var at in (int[])[32, 52, 56])
                Move(lod, at);
        }

        return Write();

        void Move(byte[] table, int at)
        {
            if (Get<uint>(table, at) >= before)
                Set(table, at, Get<uint>(table, at) + grown);
        }
    }

    /// <summary>
    /// Whether it has a point for each corner of every mesh, one mesh after the other, like the game's own faces. A new mesh would
    /// move what the game finds there.
    /// </summary>
    public bool HasPoints => Get<ushort>(Head, 48) > 0;

    public bool HasMoreLevels => Get<ushort>(Lods[1], 2) + Get<ushort>(Lods[2], 2) > 0;

    /// <summary>
    /// Only what is seen from near, written like a modded face: one level of detail and no points for the corners. What is left looks the
    /// same, and is shown from far away too.
    /// </summary>
    /// <exception cref="InvalidDataException">It has something that this does not know. The message is for people.</exception>
    public static byte[] Nearest(byte[] data)
    {
        var model = new ModelFile(data);
        var tables = data.Length - model.Data.Length;
        model.KeepNearest(tables);
        return model.Finish(tables + model.Data.Length);
    }

    /// <summary>
    /// Gives a mesh other corners and triangles, with nothing in them yet. They come behind all others, so nothing else moves. Only for
    /// models with one level of detail.
    /// </summary>
    /// <exception cref="InvalidDataException">It has something that this does not know. The message is for people.</exception>
    public static byte[] WithRoom(byte[] data, int mesh, int corners, int indices)
    {
        var model = new ModelFile(data);
        model.MakeRoom(model.Meshes[mesh], corners, indices, data.Length - model.Data.Length);
        return model.Write();
    }

    private void KeepNearest(int start)
    {
        var (first, count, vertices, indices) = (Get<ushort>(Lods[0], 0), Get<ushort>(Lods[0], 2), Get<uint>(Header, 40), Get<uint>(Header, 52));
        // Water, shadows and fog have meshes of their own, but no face has those.
        var others = Lods.Sum(l => Get<ushort>(l, 14) + Get<ushort>(l, 18) + Get<ushort>(l, 22) + Get<ushort>(l, 26));
        if (_tables is null || others > 0 || first != 0 || count == 0 || count > Meshes.Count
            || Get<uint>(Header, 16) != start || Get<uint>(Header, 28) != start + vertices || vertices + indices > Data.Length)
            throw new InvalidDataException("its parts are not in the order that is known");

        Meshes.RemoveRange(count, Meshes.Count - count);
        Declarations.RemoveRange(count, Declarations.Count - count);
        var parts = Meshes.Max(m => Get<ushort>(m, 10) + Get<ushort>(m, 12));
        Submeshes.RemoveRange(parts, Submeshes.Count - parts);
        Data = Data[..(int)(vertices + indices)];

        var (size, points) = (ShapeSize, 16 * Get<ushort>(Head, 48));
        _shapes = [.. NearestShapes(), .. _shapes.AsSpan(size, _points - size), .. _shapes.AsSpan(_points + points)];
        _points += ShapeSize - size;
        Set(Head, 4, count);
        Set(Head, 8, (ushort)parts);
        Set(Head, 48, (ushort)0);
        Head[22] = 1;
        Header[64] = 1;

        // How far away it is shown, like in modded ones.
        Set(Lods[0], 4, 0f);
        Set(Lods[0], 8, 100f);
        Lods[1].AsSpan().Clear();
        Lods[2].AsSpan().Clear();
        // Where the other two would start, and that they have nothing.
        foreach (var at in (int[])[20, 24, 32, 36])
            Set(Header, at, (uint)start + vertices + indices);
        foreach (var at in (int[])[44, 48, 56, 60])
            Set(Header, at, 0u);
    }

    /// <summary>How many bytes the shape keys have: the keys, the meshes they are for, and the corners they put in.</summary>
    private int ShapeSize => (16 * Get<ushort>(Head, 16)) + (12 * Get<ushort>(Head, 18)) + (4 * Get<ushort>(Head, 20));

    /// <summary>The shape keys without those of the levels that are gone.</summary>
    private byte[] NearestShapes()
    {
        var shapes = Get<ushort>(Head, 16);
        var old = _shapes[..ShapeSize];
        var (keys, meshes, values) = (old[..(16 * shapes)], new List<byte>(), new List<byte>());
        var firstMesh = 16 * shapes;
        var firstValue = firstMesh + (12 * Get<ushort>(Head, 18));
        for (var key = 0; key < keys.Length; key += 16)
        {
            // For each level where its meshes start, and then for each how many there are.
            var (first, count) = (Get<ushort>(keys, key + 4), Get<ushort>(keys, key + 10));
            Set(keys, key + 4, (ushort)(meshes.Count / 12));
            foreach (var at in (int[])[6, 8, 12, 14])
                Set(keys, key + at, (ushort)0);
            foreach (var m in Enumerable.Range(first, count))
            {
                if (firstMesh + (12 * (m + 1)) > firstValue)
                    throw new InvalidDataException("its shape keys are not known");
                var mesh = old.AsSpan(firstMesh + (12 * m), 12).ToArray();
                var from = firstValue + (4L * Get<uint>(mesh, 8));
                var to = from + (4L * Get<uint>(mesh, 4));
                if (to > old.Length)
                    throw new InvalidDataException("its shape keys are not known");
                Set(mesh, 8, (uint)(values.Count / 4));
                meshes.AddRange(mesh);
                values.AddRange(old.AsSpan((int)from, (int)(to - from)));
            }
        }

        Set(Head, 18, checked((ushort)(meshes.Count / 12)));
        Set(Head, 20, checked((ushort)(values.Count / 4)));
        return [.. keys, .. meshes, .. values];
    }

    private void MakeRoom(byte[] mesh, int corners, int indices, int start)
    {
        var (vertices, triangles) = (Get<uint>(Header, 40), Get<uint>(Header, 52));
        if (HasMoreLevels || HasPoints || Get<uint>(Header, 16) != start || Get<uint>(Header, 28) != start + vertices || vertices + triangles != Data.Length || Get<ushort>(mesh, 12) == 0)
            throw new InvalidDataException("its parts are not in the order that is known");

        var more = 0;
        for (var stream = 0; stream < 3; stream++)
        {
            var stride = mesh[32 + stream];
            Set(mesh, 20 + (4 * stream), stride == 0 ? 0 : (uint)(vertices + more));
            more += corners * stride;
        }

        // The triangles of a mesh always start at a multiple of eight.
        var first = Round(triangles);
        var all = Round(first + (2 * indices));
        Data = [.. Data.AsSpan(0, (int)vertices), .. new byte[more], .. Data.AsSpan((int)vertices), .. new byte[all - triangles]];

        // The shape keys know a mesh by where its triangles start.
        var before = Get<uint>(mesh, 16);
        for (var i = 0; i < Get<ushort>(Head, 18); i++)
        {
            var at = (16 * Get<ushort>(Head, 16)) + (12 * i);
            if (Get<uint>(_shapes, at) == before)
                Set(_shapes, at, (uint)(first / 2));
        }

        Set(mesh, 0, checked((ushort)corners));
        Set(mesh, 4, (uint)indices);
        Set(mesh, 16, (uint)(first / 2));
        // One part is enough for all of it.
        Set(mesh, 12, (ushort)1);
        var part = Submeshes[Get<ushort>(mesh, 10)];
        Set(part, 0, (uint)(first / 2));
        Set(part, 4, (uint)indices);

        var (sizeNow, startNow) = ((uint)(vertices + more), (uint)(start + vertices + more));
        Set(Header, 28, startNow);
        Set(Header, 40, sizeNow);
        Set(Header, 52, (uint)all);
        foreach (var at in (int[])[20, 24, 32, 36])
            Set(Header, at, startNow + (uint)all);
        Set(Lods[0], 32, startNow);
        Set(Lods[0], 44, sizeNow);
        Set(Lods[0], 48, (uint)all);
        Set(Lods[0], 56, startNow);

        static long Round(long size) => (size + 15) / 16 * 16;
    }

    /// <summary>
    /// Puts more triangles behind those of a level of detail, and moves up everything behind them. Before <see cref="Finish"/>.
    /// </summary>
    /// <returns>Where they start, like the meshes say it.</returns>
    public uint AddTriangles(int level, IReadOnlyList<ushort> corners)
    {
        var (from, size) = (Get<uint>(Header, 28 + (4 * level)), Get<uint>(Header, 52 + (4 * level)));
        var end = from + size;
        if (from < Start || end > Start + Data.Length || size == 0 || Get<uint>(Lods[level], 56) != from || Get<uint>(Lods[level], 48) != size
            || Enumerable.Range(0, 3).Any(l => l != level && Get<uint>(Header, 52 + (4 * l)) > 0 && Get<uint>(Header, 28 + (4 * l)) < end && Get<uint>(Header, 28 + (4 * l)) + Get<uint>(Header, 52 + (4 * l)) > from))
            throw new InvalidDataException("its parts are not in the order that is known");

        // The triangles of a mesh always start at a multiple of eight.
        var first = Round(size);
        var grown = Round(first + (2 * (uint)corners.Count)) - size;
        var more = new byte[grown];
        for (var i = 0; i < corners.Count; i++)
            Set(more, (int)(first - size) + (2 * i), corners[i]);
        Data = [.. Data.AsSpan(0, (int)end - Start), .. more, .. Data.AsSpan((int)end - Start)];

        MoveBehind(end, grown);
        Set(Header, 52 + (4 * level), size + grown);
        Set(Lods[level], 48, size + grown);
        return first / 2;

        static uint Round(uint bytes) => (bytes + 15) / 16 * 16;
    }

    /// <summary>
    /// Puts more corners behind those of a level of detail, and moves up everything behind them. Before <see cref="Finish"/>.
    /// </summary>
    /// <param name="streams">The three pieces of the corners.</param>
    /// <returns>Where each piece starts, like the meshes say it.</returns>
    public uint[] AddCorners(int level, byte[][] streams)
    {
        var (from, size) = (Get<uint>(Header, 16 + (4 * level)), Get<uint>(Header, 40 + (4 * level)));
        var end = from + size;
        // The triangles come right behind the corners.
        if (from < Start || end > Start + Data.Length || size == 0 || Get<uint>(Lods[level], 52) != from || Get<uint>(Lods[level], 44) != size || Get<uint>(Header, 28 + (4 * level)) != end
            || streams.Any(s => s.Length % 4 != 0) || size % 4 != 0)
            throw new InvalidDataException("its parts are not in the order that is known");

        Data = [.. Data.AsSpan(0, (int)end - Start), .. streams[0], .. streams[1], .. streams[2], .. Data.AsSpan((int)end - Start)];
        var grown = (uint)streams.Sum(s => s.Length);
        MoveBehind(end, grown);
        Set(Header, 40 + (4 * level), size + grown);
        Set(Lods[level], 44, size + grown);
        return [size, size + (uint)streams[0].Length, size + (uint)(streams[0].Length + streams[1].Length)];
    }

    private void MoveBehind(uint end, uint grown)
    {
        for (var at = 16; at < 40; at += 4)
            Move(Header, at);
        foreach (var lod in Lods)
        {
            foreach (var at in (int[])[32, 52, 56])
                Move(lod, at);
        }

        void Move(byte[] table, int at)
        {
            if (Get<uint>(table, at) >= end)
                Set(table, at, Get<uint>(table, at) + grown);
        }
    }

    /// <summary>What the shape keys change in one mesh.</summary>
    /// <param name="Number">The place of this in the list of the keys, for <see cref="Copy"/>.</param>
    /// <param name="Corners">For each place in the triangles of the mesh the corner that it gets.</param>
    public sealed record Change(int Number, Dictionary<int, ushort> Corners);

    /// <param name="start">Where the triangles of the mesh start. The keys know it by that.</param>
    public List<Change> ChangesOf(int level, uint start)
    {
        var result = new List<Change>();
        var (keys, firstMesh) = (Get<ushort>(Head, 16), 16 * Get<ushort>(Head, 16));
        for (var key = 0; key < keys; key++)
        {
            foreach (var m in Enumerable.Range(Get<ushort>(_shapes, (16 * key) + 4 + (2 * level)), Get<ushort>(_shapes, (16 * key) + 10 + (2 * level))))
            {
                var values = ValuesOf(m);
                if (Get<uint>(_shapes, firstMesh + (12 * m)) != start || result.Any(r => r.Number == m))
                    continue;
                var corners = new Dictionary<int, ushort>();
                for (var v = 0; v < values.Length; v += 4)
                    corners[Get<ushort>(values, v)] = Get<ushort>(values, v + 2);
                result.Add(new Change(m, corners));
            }
        }

        return result;
    }

    private byte[] ValuesOf(int m)
    {
        var firstMesh = 16 * Get<ushort>(Head, 16);
        var firstValue = firstMesh + (12 * Get<ushort>(Head, 18));
        if (firstMesh + (12 * (m + 1)) > firstValue)
            throw new InvalidDataException("its shape keys are not known");
        var from = firstValue + (4L * Get<uint>(_shapes, firstMesh + (12 * m) + 8));
        var to = from + (4L * Get<uint>(_shapes, firstMesh + (12 * m) + 4));
        return to <= ShapeSize ? _shapes[(int)from..(int)to] : throw new InvalidDataException("its shape keys are not known");
    }

    /// <summary>A mesh that was made from another one, and what the shape keys change in it.</summary>
    /// <param name="From">Where the triangles of the other one start.</param>
    /// <param name="To">Where its own start.</param>
    /// <param name="Changed">For each <see cref="Change"/> of the other one.</param>
    public sealed record Copy(int Level, uint From, uint To, Dictionary<int, List<(int Place, ushort Corner)>> Changed);

    /// <summary>
    /// Puts the shape keys of copies next to those of the mesh they come from. Without this they would keep their shape when the body
    /// changes.
    /// </summary>
    public void CopyShapes(IReadOnlyList<Copy> copies)
    {
        var (shapes, all) = (Get<ushort>(Head, 16), ShapeSize);
        var (keys, meshes, values) = (_shapes[..(16 * shapes)], new List<byte>(), new List<byte>());
        for (var key = 0; key < keys.Length; key += 16)
        {
            for (var level = 0; level < 3; level++)
            {
                var (first, count) = (Get<ushort>(keys, key + 4 + (2 * level)), Get<ushort>(keys, key + 10 + (2 * level)));
                var now = meshes.Count / 12;
                foreach (var m in Enumerable.Range(first, count))
                {
                    var own = ValuesOf(m);
                    var start = Get<uint>(_shapes, (16 * shapes) + (12 * m));
                    Add(start, own);
                    foreach (var copy in copies.Where(c => c.Level == level && c.From == start))
                    {
                        if (!copy.Changed.TryGetValue(m, out var changed) || changed.Count == 0)
                            continue;
                        // More than that cannot be written.
                        if (changed.Any(c => c.Place > ushort.MaxValue))
                            throw new InvalidDataException("it is too big to cover only a part of it");
                        Add(copy.To, [.. changed.SelectMany(c => (byte[])[.. BitConverter.GetBytes((ushort)c.Place), .. BitConverter.GetBytes(c.Corner)])]);
                    }
                }

                Set(keys, key + 4 + (2 * level), (ushort)(count == 0 ? 0 : now));
                Set(keys, key + 10 + (2 * level), (ushort)((meshes.Count / 12) - now));
            }
        }

        if (meshes.Count / 12 > ushort.MaxValue || values.Count / 4 > ushort.MaxValue)
            throw new InvalidDataException("it is too big to cover only a part of it");
        _shapes = [.. keys, .. meshes, .. values, .. _shapes.AsSpan(all)];
        _points += keys.Length + meshes.Count + values.Count - all;
        Set(Head, 18, (ushort)(meshes.Count / 12));
        Set(Head, 20, (ushort)(values.Count / 4));

        void Add(uint start, byte[] changed)
        {
            meshes.AddRange(BitConverter.GetBytes(start));
            meshes.AddRange(BitConverter.GetBytes((uint)(changed.Length / 4)));
            meshes.AddRange(BitConverter.GetBytes((uint)(values.Count / 4)));
            values.AddRange(changed);
        }
    }

    public IEnumerable<byte[]> PartsOf(byte[] mesh) => Submeshes.GetRange(Get<ushort>(mesh, 10), Get<ushort>(mesh, 12));

    /// <summary>The name of a bone by its place in a table, or null.</summary>
    public string? BoneIn(int table, int place)
        => _tables is not null && table < _tables.Count && place < _tables[table].Count && _tables[table][place] is var bone && bone < _bones.Count ? NameAt(_bones[bone]) : null;

    /// <summary>
    /// Shape keys put other corners into the triangles. This makes them put in what is there already, so they do nothing, and the
    /// face is the one that is in the triangles now.
    /// </summary>
    /// <param name="indices">Where the triangles start in the data.</param>
    public void KeepShape(int indices)
    {
        var (shapes, meshes, values) = (Get<ushort>(Head, 16), Get<ushort>(Head, 18), Get<ushort>(Head, 20));
        for (var i = 0; i < meshes; i++)
        {
            var mesh = (16 * shapes) + (12 * i);
            for (var v = 0; v < Get<uint>(_shapes, mesh + 4); v++)
            {
                var value = checked((16 * shapes) + (12 * meshes) + (4 * (int)(Get<uint>(_shapes, mesh + 8) + v)));
                var at = checked(indices + (2 * (int)(Get<uint>(_shapes, mesh) + Get<ushort>(_shapes, value))));
                if (value >= (16 * shapes) + (12 * meshes) + (4 * values) || at < 0 || at + 2 > Data.Length)
                    throw new InvalidDataException("its shape keys are not known");
                Set(_shapes, value + 2, Get<ushort>(Data, at));
            }
        }
    }

    public byte[] Write()
    {
        var bones = _tables is null ? _rawTables : WriteTables(_tables);
        if (!_old)
            Set(Head, 44, (ushort)((bones.Length - (4 * Get<ushort>(Head, 14))) / 2));

        var tables = new MemoryStream();
        Number(StringCount);
        Number(_afterCount);
        Number((uint)Strings.Count);
        foreach (var part in (IEnumerable<byte[]>)[[.. Strings], Head, _elements, .. Lods, .. Meshes, _attributes, .. Submeshes, _shadowParts])
            tables.Write(part);
        foreach (var material in Materials)
            Number(material);
        foreach (var bone in _bones)
            Number(bone);
        tables.Write(bones);
        tables.Write(_shapes);
        foreach (var box in _boxes)
            tables.Write(box);

        Set(Header, 4, (uint)(DeclarationSize * Declarations.Count));
        Set(Header, 8, (uint)tables.Length);
        Set(Header, 12, (ushort)Declarations.Count);
        var all = new MemoryStream();
        foreach (var part in (IEnumerable<byte[]>)[Header, .. Declarations, tables.ToArray(), Data])
            all.Write(part);
        return all.ToArray();

        void Number<T>(T value) where T : unmanaged => tables.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));
    }

    private void Skip(int size) => Take(size);

    private byte[] Take(int size)
    {
        if (size < 0 || _at + size > _source.Length)
            throw new InvalidDataException("it is shorter than it says");
        _at += size;
        return _source[(_at - size).._at];
    }

    private List<byte[]> Many(int count, int size)
    {
        var all = new List<byte[]>(count);
        for (var i = 0; i < count; i++)
            all.Add(Take(size));
        return all;
    }

    public static T Get<T>(byte[] data, int at) where T : unmanaged => MemoryMarshal.Read<T>(data.AsSpan(at));

    public static void Set<T>(byte[] data, int at, T value) where T : unmanaged => MemoryMarshal.Write(data.AsSpan(at), in value);
}
