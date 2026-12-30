using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

using static SkinCensorSync.ModelFile;

namespace SkinCensorSync;

/// <summary>
/// A part of a mesh with a smooth edge. The triangles at the edge are cut, and big ones are split before that. Each new corner is a mix of
/// corners of the mesh, so it lies on the skin, moves like it, and changes with the shape keys like it.
/// </summary>
internal sealed class LayerMesh
{
    /// <summary>Near the edge no side of a triangle is longer than this, in metres.</summary>
    private const float Finest = 0.008f;

    private const int MostSplits = 5;

    private readonly MeshData _mesh;
    private readonly Func<Mix, float> _inside;
    private readonly Dictionary<Mix, float> _known = [];
    private readonly Dictionary<(int, int, int, int, int, int), ushort> _numbers = [];
    private readonly List<Mix> _corners = [];

    /// <summary>For each corner of the triangles, where its triangle starts in the list of the mesh, and how much it has of each corner.</summary>
    private readonly List<(int Triangle, Vector3 Shares)> _sources = [];

    /// <summary>A place on a triangle: how much it has of each of its corners.</summary>
    public readonly record struct Mix(int A, int B, int C, float OfA, float OfB, float OfC);

    /// <summary>The corners of the triangles, by their place in <see cref="Corners"/>.</summary>
    public List<ushort> Triangles { get; } = [];

    public IReadOnlyList<Mix> Corners => _corners;

    /// <param name="inside">More than 0 for what belongs to the part, best in metres from the edge.</param>
    public LayerMesh(MeshData mesh, Func<Mix, float> inside) => (_mesh, _inside) = (mesh, inside);

    /// <summary>Adds what is inside of these triangles of the mesh.</summary>
    /// <returns>How many corners were added to <see cref="Triangles"/>.</returns>
    public int Add(int from, int count)
    {
        var before = Triangles.Count;
        var now = new List<(int At, Vector3 A, Vector3 B, Vector3 C)>();
        for (var i = from; i < from + count; i += 3)
            now.Add((i, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ));

        for (var round = 0; round < MostSplits; round++)
        {
            var next = new List<(int, Vector3, Vector3, Vector3)>();
            foreach (var (at, a, b, c) in now)
            {
                // Whether a side is split only depends on that side, so the triangle on the other side of it does the same and there is no gap.
                var (ab, bc, ca) = (IsLong(at, a, b), IsLong(at, b, c), IsLong(at, c, a));
                var (x, y, z) = ((a + b) / 2, (b + c) / 2, (c + a) / 2);
                switch (ab, bc, ca)
                {
                    case (false, false, false): next.Add((at, a, b, c)); break;
                    case (true, true, true): next.AddRange([(at, a, x, z), (at, x, b, y), (at, z, y, c), (at, x, y, z)]); break;
                    case (true, false, false): next.AddRange([(at, a, x, c), (at, x, b, c)]); break;
                    case (false, true, false): next.AddRange([(at, b, y, a), (at, y, c, a)]); break;
                    case (false, false, true): next.AddRange([(at, c, z, b), (at, z, a, b)]); break;
                    case (true, true, false): next.AddRange([(at, x, b, y), (at, a, x, y), (at, a, y, c)]); break;
                    case (false, true, true): next.AddRange([(at, y, c, z), (at, b, y, z), (at, b, z, a)]); break;
                    case (true, false, true): next.AddRange([(at, z, a, x), (at, c, z, x), (at, c, x, b)]); break;
                }
            }

            var done = next.Count == now.Count;
            now = next;
            if (done)
                break;
        }

        foreach (var (at, a, b, c) in now)
            Cut(at, [a, b, c]);
        return Triangles.Count - before;
    }

    private bool IsLong(int at, Vector3 a, Vector3 b)
    {
        var length = Vector3.Distance(PlaceOf(At(at, a)), PlaceOf(At(at, b)));
        return length > Finest && MathF.Min(MathF.Abs(Inside(At(at, a))), MathF.Abs(Inside(At(at, b)))) < length;
    }

    private void Cut(int at, Vector3[] corners)
    {
        var shape = new List<Vector3>();
        for (var i = 0; i < 3; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % 3]);
            var (here, there) = (Inside(At(at, a)), Inside(At(at, b)));
            if (here > 0)
                shape.Add(a);
            if (here > 0 != there > 0)
                shape.Add(Vector3.Lerp(a, b, here / (here - there)));
        }

        for (var i = 2; i < shape.Count; i++)
        {
            foreach (var shares in (Vector3[])[shape[0], shape[i - 1], shape[i]])
            {
                Triangles.Add(NumberOf(At(at, shares)));
                _sources.Add((at, shares));
            }
        }
    }

    /// <summary>What a shape key puts in for this, by the places in <see cref="Triangles"/>. It can need more corners.</summary>
    /// <param name="changed">For each place in the list of the mesh the corner that it gets.</param>
    public List<(int Place, ushort Corner)> With(IReadOnlyDictionary<int, ushort> changed)
    {
        var result = new List<(int, ushort)>();
        for (var i = 0; i < _sources.Count; i++)
        {
            var (at, shares) = _sources[i];
            if (!Enumerable.Range(at, 3).Any(changed.ContainsKey))
                continue;
            var number = NumberOf(At(at, shares, changed));
            if (number != Triangles[i])
                result.Add((i, number));
        }

        return result;
    }

    private Mix At(int at, Vector3 shares, IReadOnlyDictionary<int, ushort>? changed = null)
    {
        int Corner(int i) => changed is not null && changed.TryGetValue(at + i, out var other) ? other : _mesh.IndexAt(at + i);
        // In the same order for every triangle, so what two of them share is really the same.
        Span<(int Corner, float Share)> of = [(Corner(0), shares.X), (Corner(1), shares.Y), (Corner(2), shares.Z)];
        of.Sort((a, b) => a.Share > 0 == b.Share > 0 ? a.Corner.CompareTo(b.Corner) : a.Share > 0 ? -1 : 1);
        // Those that it has nothing of do not matter.
        for (var i = 1; i < 3; i++)
        {
            if (of[i].Share <= 0)
                of[i] = (of[0].Corner, 0);
        }

        return new Mix(of[0].Corner, of[1].Corner, of[2].Corner, of[0].Share, of[1].Share, of[2].Share);
    }

    private float Inside(Mix mix)
    {
        if (!_known.TryGetValue(mix, out var inside))
            _known[mix] = inside = _inside(mix);
        return inside;
    }

    private Vector3 PlaceOf(Mix mix) => (_mesh.At(mix.A) * mix.OfA) + (_mesh.At(mix.B) * mix.OfB) + (_mesh.At(mix.C) * mix.OfC);

    private ushort NumberOf(Mix mix)
    {
        var key = (mix.A, mix.B, mix.C, Step(mix.OfA), Step(mix.OfB), Step(mix.OfC));
        if (_numbers.TryGetValue(key, out var number))
            return number;
        if (_corners.Count >= ushort.MaxValue)
            throw new InvalidDataException("it is too big to cover only a part of it");
        _numbers[key] = number = (ushort)_corners.Count;
        _corners.Add(mix);
        return number;

        static int Step(float share) => (int)MathF.Round(share * 10000);
    }
}
