using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using static SkinCensorSync.ModelFile;

namespace SkinCensorSync;

/// <summary>What is known about a model, for somebody who helps from far away. Never with a name of a mod or a folder in it.</summary>
public static class BodyReport
{
    /// <param name="skins">Which materials of a body are skin, or null for a face.</param>
    public static IEnumerable<string> Of(byte[] data, IReadOnlySet<string>? skins)
    {
        var lines = new List<string>();
        try
        {
            var model = new ModelFile(data);
            lines.Add($"{data.Length / 1024} KB, meshes for each level of detail: {string.Join(", ", model.Lods.Select(l => Get<ushort>(l, 2)))}");
            var (first, count) = (Get<ushort>(model.Lods[0], 0), Get<ushort>(model.Lods[0], 2));
            var meshes = model.Meshes.GetRange(first, count);
            foreach (var mesh in meshes)
            {
                // The name of any other material could be that of a mod.
                var kind = SkinLayer.KindOf(model.MaterialOf(mesh));
                lines.Add($"{(kind is null ? "clothes" : skins?.Contains(kind) == false ? $"{kind} (left alone)" : kind)}: {Get<ushort>(mesh, 0)} corners, {Get<uint>(mesh, 4) / 3} triangles, {Get<ushort>(mesh, 12)} parts, written as {MeshData.FormatOf(model, mesh)}");
            }

            var unused = model.Materials.Where(m => !model.Meshes.Any(mesh => model.MaterialOf(mesh) == model.NameAt(m))).Select(m => SkinLayer.KindOf(model.NameAt(m))).OfType<string>().ToArray();
            if (unused.Length > 0)
                lines.Add($"materials that nothing uses: {string.Join(", ", unused)}");

            if (skins is not null)
                lines.AddRange(OfSkin(model, [.. meshes.Where(m => SkinLayer.KindOf(model.MaterialOf(m)) is { } kind && skins.Contains(kind))]));
        }
        catch (Exception ex)
        {
            // A message of the system can have a folder in it.
            lines.Add($"cannot be read: {(ex is InvalidDataException ? ex.Message : ex.GetType().Name)}");
        }

        return lines;
    }

    private static IEnumerable<string> OfSkin(ModelFile model, byte[][] skins)
    {
        var finder = new BodyFinder(model, skins);
        var triangles = new Dictionary<BodyParts, int>();
        var bones = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var mesh in skins)
        {
            var data = new MeshData(model, 0, mesh);
            var inside = finder.In(model, data);
            foreach (var part in BodyFinder.Each)
            {
                var layer = new LayerMesh(data, mix => inside(mix, part));
                triangles[part] = triangles.GetValueOrDefault(part) + (layer.Add(0, data.Indices) / 3);
            }

            for (var c = 0; c < data.Corners; c++)
            {
                for (var i = 0; i < data.BonesOfCorner; i++)
                {
                    if (data.BoneOf(c, i) is { Weight: > 0, Bone: var bone } && model.BoneIn(data.Table, bone) is { } name)
                        bones.Add(name);
                }
            }
        }

        yield return $"triangles of the layer: {string.Join(", ", BodyFinder.Each.Select(p => $"{p} {triangles.GetValueOrDefault(p)}"))}";
        yield return finder.Middle is { } middle ? FormattableString.Invariant($"legs meet {middle.Y:0.000} high and {middle.Z:0.000} in front, size {finder.Size:0.00}") : "where the legs meet is not in it";
        yield return $"bones of the skin: {string.Join(", ", bones)}";
    }
}
