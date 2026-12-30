using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;

using static SkinCensorSync.ModelFile;

namespace SkinCensorSync;

/// <summary>
/// Reads where the corners of a mesh are, which bones move them, and its triangles. The game writes the weights as type 5, and mods as 8
/// or 17.
/// </summary>
internal sealed class MeshData
{
    private readonly byte[] _data;
    private readonly byte[] _mesh;
    private readonly int _corners;
    private readonly int _indices;
    private readonly byte[] _declaration;
    private readonly (int Start, int Stride, byte Type, int Stream, int Offset) _place, _weights, _bones;

    public int Corners { get; }
    public int Indices { get; }

    /// <summary>How many bones can move a corner.</summary>
    public int BonesOfCorner { get; }

    /// <param name="level">The level of detail that it is in.</param>
    public MeshData(ModelFile model, int level, byte[] mesh)
    {
        (_data, _mesh, Corners, Indices) = (model.Data, mesh, Get<ushort>(mesh, 0), checked((int)Get<uint>(mesh, 4)));
        _corners = checked((int)Get<uint>(model.Header, 16 + (4 * level)) - model.Start);
        _indices = checked((int)Get<uint>(model.Header, 28 + (4 * level)) - model.Start + (2 * (int)Get<uint>(mesh, 16)));
        var declaration = _declaration = model.Declarations[model.Meshes.IndexOf(mesh)];
        (_place, _weights, _bones) = (Find(0), Find(1), Find(2));
        BonesOfCorner = Math.Min(SizeOf(_weights.Type), SizeOf(_bones.Type));
        if (_place.Type is not (2 or 3 or 14) || _weights.Type is not (5 or 8 or 17) || _bones.Type is not (5 or 17) || Indices % 3 != 0
            || _indices < 0 || (long)_indices + (2L * Indices) > _data.Length || Enumerable.Range(0, Indices).Any(i => IndexAt(i) >= Corners))
            throw new InvalidDataException("its corners are written in a way that is not known");

        (int, int, byte, int, int) Find(byte usage)
        {
            for (var at = 0; at < declaration.Length && declaration[at] != 255; at += 8)
            {
                if (declaration[at + 3] != usage || declaration[at + 4] != 0 || declaration[at] > 2)
                    continue;

                var (stream, offset, type) = (declaration[at], declaration[at + 1], declaration[at + 2]);
                var (start, stride) = (_corners + (long)Get<uint>(mesh, 20 + (4 * stream)), mesh[32 + stream]);
                if (offset + SizeOf(type) <= stride && start >= 0 && start + ((long)stride * Corners) <= _data.Length)
                    return ((int)start + offset, stride, type, stream, offset);
            }

            return (0, 0, 255, 0, 0);
        }
    }

    /// <summary>How the places, the weights and the bones of the corners are written, for the report. 255 is for one that it does not have.</summary>
    public static string FormatOf(ModelFile model, byte[] mesh)
    {
        var declaration = model.Declarations[model.Meshes.IndexOf(mesh)];
        return string.Join('/', Enumerable.Range(0, 3).Select(usage =>
        {
            for (var at = 0; at < declaration.Length && declaration[at] != 255; at += 8)
            {
                if (declaration[at + 3] == usage && declaration[at + 4] == 0)
                    return declaration[at + 2];
            }

            return (byte)255;
        }));
    }

    /// <summary>The corners of a layer, in up to three pieces like those of the mesh.</summary>
    public byte[][] Write(IReadOnlyList<LayerMesh.Mix> corners)
    {
        var result = Enumerable.Range(0, 3).Select(s => new byte[_mesh[32 + s] * corners.Count]).ToArray();
        for (var c = 0; c < corners.Count; c++)
        {
            var mix = corners[c];
            var most = mix.OfA >= mix.OfB && mix.OfA >= mix.OfC ? mix.A : mix.OfB >= mix.OfC ? mix.B : mix.C;
            for (var s = 0; s < 3; s++)
                Raw(s, most).CopyTo(result[s].AsSpan(_mesh[32 + s] * c));
            if (mix.OfA >= 1)
                continue;

            for (var at = 0; at < _declaration.Length && _declaration[at] != 255; at += 8)
            {
                var (stream, offset, type, usage) = (_declaration[at], _declaration[at + 1], _declaration[at + 2], _declaration[at + 3]);
                if (stream > 2 || usage is 1 or 2)
                    continue;
                var to = result[stream].AsSpan((_mesh[32 + stream] * c) + offset);
                var a = Raw(stream, mix.A)[offset..];
                var b = Raw(stream, mix.B)[offset..];
                var d = Raw(stream, mix.C)[offset..];
                switch (type)
                {
                    // Numbers, half numbers, and parts of 255. Anything else stays as it is in the nearest corner.
                    case <= 3:
                        for (var i = 0; i <= type; i++)
                            Set(to, 4 * i, (Get<float>(a, 4 * i) * mix.OfA) + (Get<float>(b, 4 * i) * mix.OfB) + (Get<float>(d, 4 * i) * mix.OfC));
                        if (usage == 3 && type >= 2)
                            Set(to, 0, Vector3.Normalize(Get<Vector3>(to, 0)));
                        break;
                    case 13 or 14:
                        for (var i = 0; i < (type == 13 ? 2 : 4); i++)
                            Set(to, 2 * i, (Half)(((float)Get<Half>(a, 2 * i) * mix.OfA) + ((float)Get<Half>(b, 2 * i) * mix.OfB) + ((float)Get<Half>(d, 2 * i) * mix.OfC)));
                        break;
                    case 8:
                        // The last one of a direction (5, 6) only says which way around it is.
                        for (var i = 0; i < (usage is 5 or 6 ? 3 : 4); i++)
                            to[i] = (byte)MathF.Round((a[i] * mix.OfA) + (b[i] * mix.OfB) + (d[i] * mix.OfC));
                        break;
                }
            }

            WriteBones(mix, result[_weights.Stream].AsSpan((_weights.Stride * c) + _weights.Offset), result[_bones.Stream].AsSpan((_bones.Stride * c) + _bones.Offset));
        }

        return result;
    }

    private ReadOnlySpan<byte> Raw(int stream, int corner) => _data.AsSpan(_corners + (int)Get<uint>(_mesh, 20 + (4 * stream)) + (corner * _mesh[32 + stream]), _mesh[32 + stream]);

    private void WriteBones(LayerMesh.Mix mix, Span<byte> weights, Span<byte> bones)
    {
        var all = new Dictionary<byte, float>();
        foreach (var (corner, share) in ((int, float)[])[(mix.A, mix.OfA), (mix.B, mix.OfB), (mix.C, mix.OfC)])
        {
            for (var i = 0; share > 0 && i < BonesOfCorner; i++)
            {
                if (BoneOf(corner, i) is { Weight: > 0 } moved)
                    all[moved.Bone] = all.GetValueOrDefault(moved.Bone) + (moved.Weight * share);
            }
        }

        var most = all.OrderByDescending(b => b.Value).ThenBy(b => b.Key).Take(BonesOfCorner).ToArray();
        if (most.Length == 0)
            return;

        weights[..BonesOfCorner].Clear();
        bones[..BonesOfCorner].Fill(most[0].Key);
        var (sum, left) = (most.Sum(b => b.Value), 255);
        for (var i = most.Length - 1; i >= 0; i--)
        {
            // With room for eight, the first four are in every other place.
            var place = BonesOfCorner == 8 ? i < 4 ? 2 * i : (2 * i) - 7 : i;
            var weight = i == 0 ? left : (int)MathF.Round(255 * most[i].Value / sum);
            (weights[place], bones[place], left) = ((byte)weight, most[i].Key, left - weight);
        }
    }

    public ushort IndexAt(int i) => Get<ushort>(_data, _indices + (2 * i));

    public Vector3 At(int corner)
    {
        var at = _place.Start + (corner * _place.Stride);
        return _place.Type == 14
            ? new Vector3((float)Get<Half>(_data, at), (float)Get<Half>(_data, at + 2), (float)Get<Half>(_data, at + 4))
            : Get<Vector3>(_data, at);
    }

    /// <summary>One of the bones of a corner, by its place in the table of the mesh, and how much it moves it.</summary>
    public (byte Bone, byte Weight) BoneOf(int corner, int i)
        => (_data[_bones.Start + (corner * _bones.Stride) + i], _data[_weights.Start + (corner * _weights.Stride) + i]);

    public int Table => Get<ushort>(_mesh, 14);

    private static T Get<T>(ReadOnlySpan<byte> data, int at) where T : unmanaged => MemoryMarshal.Read<T>(data[at..]);
    private static void Set<T>(Span<byte> data, int at, T value) where T : unmanaged => MemoryMarshal.Write(data[at..], in value);

    private static int SizeOf(byte type) => type switch { 5 or 8 => 4, 14 or 17 => 8, 2 => 12, 3 => 16, _ => 0 };
}
