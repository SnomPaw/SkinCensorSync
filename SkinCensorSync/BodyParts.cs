using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

using static SkinCensorSync.ModelFile;

namespace SkinCensorSync;

/// <summary>What to cover. Saved as a number: new ones at the end.</summary>
[Flags]
public enum BodyParts
{
    /// <summary>All of the skin. The face is not one of them, since it is a setting of its own.</summary>
    All = 0,

    /// <summary>Both breasts, and what is between them where they are near each other.</summary>
    Chest = 1,

    /// <summary>All of it, up to the belly.</summary>
    Crotch = 2,
    Butt = 4,
    Feet = 8,

    /// <summary>Nothing of the body, for only the face.</summary>
    None = 16,

    /// <summary>Straight across, from the top of the breasts to where they end below.</summary>
    WholeChest = 32,

    /// <summary>Each of them, with nothing in between.</summary>
    Breasts = 64,

    /// <summary>Only what the crotch has in the middle.</summary>
    PrivateParts = 128
}

/// <summary>
/// Finds the parts of a body in a model by the bones that move its corners. Bodies with more bones (IVCS) have some for all of them.
/// Others only have those of the chest, so the crotch and the butt are also found by the place where the legs meet.
/// </summary>
internal sealed class BodyFinder
{
    public static readonly ImmutableArray<BodyParts> Each = [.. Chests, BodyParts.Butt, .. Crotches, BodyParts.Feet];

    /// <summary>Of these only one makes sense, since each is a part of the one before.</summary>
    public static ImmutableArray<BodyParts> Chests => [BodyParts.WholeChest, BodyParts.Chest, BodyParts.Breasts];

    public static ImmutableArray<BodyParts> Crotches => [BodyParts.Crotch, BodyParts.PrivateParts];

    /// <summary>The ones that this can be chosen instead of, itself included.</summary>
    public static ImmutableArray<BodyParts> GroupOf(BodyParts part) => Chests.Contains(part) ? Chests : Crotches.Contains(part) ? Crotches : [part];

    private static readonly string[] CrotchBones = ["iv_omanko", "iv_kuritto", "iv_inshin", "iv_koumon"];

    /// <summary>These hang lower than where the legs meet, so they must not be taken for that.</summary>
    private static readonly string[] MaleBones = ["iv_ochinko", "iv_kougan", "iv_funyachin"];

    /// <summary>How high it is on the body that this was measured on (a Hyur woman, which most clothes are made for), in metres.</summary>
    private const float UsualHeight = 0.85f;

    /// <summary>How far around the weights are evened out, in metres. Otherwise the edge is as uneven as they are.</summary>
    private const float Around = 0.025f;

    /// <summary>How much the bones of the chest have to move it.</summary>
    private const float IsChest = 0.15f;

    /// <summary>
    /// The same to the middle of the body and below. There a breast ends in a fold, and its bones hardly move that anymore. To the outside
    /// it would go around to the back with so little.
    /// </summary>
    private const float IsFold = 0.035f;

    /// <summary>The chest is looked at in slices as high as this, in metres.</summary>
    private const float Slice = 0.005f;

    /// <summary>The corners near a place, in cubes as big as <see cref="Around"/>.</summary>
    private readonly ILookup<(int, int, int), Sample> _samples;

    /// <summary>For each slice, how far the breasts are from the middle, and how far in front that is.</summary>
    private readonly Dictionary<int, (float Gap, float Front)> _gaps = [];

    /// <summary>Up to this far from the middle the skin between the breasts belongs to them.</summary>
    private readonly float _closed;

    /// <summary>The middle of a breast from the front, as if both were on the left.</summary>
    private readonly Vector2 _breast;

    /// <summary>Around both breasts. Empty when there are none.</summary>
    private readonly (Vector3 Least, Vector3 Most) _chest;

    /// <summary>Where the legs meet, or null when the model does not have that.</summary>
    public Vector3? Middle { get; }

    /// <summary>How big the body is, with 1 for the one that this was measured on.</summary>
    public float Size { get; } = 1;

    /// <param name="Area">How much skin it stands for.</param>
    private readonly record struct Sample(Vector3 At, float Chest, float Butt, float Area);

    /// <param name="skins">All meshes with skin that are seen from near.</param>
    public BodyFinder(ModelFile model, IEnumerable<byte[]> skins)
    {
        var all = new List<Corner>();
        var samples = new List<Sample>();
        foreach (var mesh in skins)
        {
            var data = new MeshData(model, 0, mesh);
            var (corners, areas) = (Read(model, data), new float[data.Corners]);
            for (var i = 0; i < data.Indices; i += 3)
            {
                var (a, b, c) = (data.IndexAt(i), data.IndexAt(i + 1), data.IndexAt(i + 2));
                var area = Vector3.Cross(data.At(b) - data.At(a), data.At(c) - data.At(a)).Length() / 6;
                (areas[a], areas[b], areas[c]) = (areas[a] + area, areas[b] + area, areas[c] + area);
            }

            all.AddRange(corners);
            // The others are only there for the shape keys.
            samples.AddRange(corners.Zip(areas).Where(c => c.Second > 0).Select(c => new Sample(c.First.At, c.First.Chest, c.First.Butt, c.Second)));
        }

        _samples = samples.ToLookup(s => CubeOf(s.At));
        var most = samples.Select(s => s.Chest).DefaultIfEmpty().Max();
        var breast = samples.Where(s => s.Chest > 0.6f * most).ToArray();
        _breast = breast.Aggregate(Vector2.Zero, (sum, s) => sum + (new Vector2(MathF.Abs(s.At.X), s.At.Y) * s.Area)) / MathF.Max(breast.Sum(s => s.Area), float.Epsilon);
        _closed = FindGaps(samples);
        var breasts = samples.Where(s => s.Chest > 0.01f && Breasts(s.At) > 0).Select(s => s.At).ToArray();
        if (breasts.Length > 0)
            _chest = (breasts.Aggregate(Vector3.Min), breasts.Aggregate(Vector3.Max));
        var hips = all.Where(c => c.Hips > 0.4f && c.LeftLeg + c.RightLeg + c.Crotch > 0.05f).ToArray();
        if (hips.Any(c => c.Male < 0.05f))
            hips = [.. hips.Where(c => c.Male < 0.05f)];
        // With a string between the legs the skin right in the middle can be missing.
        foreach (var near in (float[])[0.01f, 0.035f])
        {
            var middle = hips.Where(c => MathF.Abs(c.At.X) < near).ToArray();
            if (middle.Length == 0)
                continue;

            var low = middle.Min(c => c.At.Y);
            // Lalafell have short legs for their size, so the height alone would make it too small.
            Size = Math.Clamp(low / UsualHeight, 0.75f, 1.4f);
            var around = middle.Where(c => c.At.Y < low + (0.02f * Size)).ToArray();
            Middle = new Vector3(0, low, (around.Min(c => c.At.Z) + around.Max(c => c.At.Z)) / 2);
            break;
        }
    }

    private float FindGaps(List<Sample> samples)
    {
        var chest = samples.Where(s => s.Chest > 0.02f && EvenAt(s.At).Chest > IsChest).ToArray();
        var found = new Dictionary<int, (float Gap, float Front)>();
        foreach (var slice in chest.GroupBy(s => (int)MathF.Floor(s.At.Y / Slice)))
        {
            var (left, right) = (slice.Where(s => s.At.X > 0).ToArray(), slice.Where(s => s.At.X < 0).ToArray());
            if (left.Length == 0 || right.Length == 0)
                continue;
            var (l, r) = (left.MinBy(s => s.At.X), right.MaxBy(s => s.At.X));
            found[slice.Key] = (MathF.Max(l.At.X, -r.At.X), MathF.Min(l.At.Z, r.At.Z));
        }

        if (found.Count == 0)
            return 0;

        // Each slice only has a few corners, so it takes some of its neighbors into account.
        for (var i = found.Keys.Min(); i <= found.Keys.Max(); i++)
        {
            var near = Enumerable.Range(i - 2, 5).Where(found.ContainsKey).Select(n => found[n]).ToArray();
            if (near.Length > 0)
                _gaps[i] = (near.Average(n => n.Gap), near.Min(n => n.Front));
        }

        return Math.Clamp(1.4f * _gaps.Values.Min(g => g.Gap), 0.03f, 0.05f);
    }

    /// <summary>"chest, butt and face".</summary>
    public static string Names(BodyParts parts, bool face = false, string and = "and")
    {
        string[] names = [.. Each.Where(p => (parts & p) != 0).Select(NameOf), .. face ? (string[])["face"] : []];
        return names.Length < 2 ? string.Concat(names) : $"{string.Join(", ", names[..^1])} {and} {names[^1]}";
    }

    private static string NameOf(BodyParts part) => part switch
    {
        BodyParts.WholeChest => "whole chest",
        BodyParts.PrivateParts => "private parts",
        _ => part.ToString().ToLowerInvariant()
    };

    /// <summary>For a mesh, how far inside of a part a place on it is. More than 0 is inside. About in metres.</summary>
    public Func<LayerMesh.Mix, BodyParts, float> In(ModelFile model, MeshData mesh)
    {
        var corners = Read(model, mesh);
        return (mix, part) => part switch
        {
            BodyParts.WholeChest => WholeChest(Of(mix)),
            BodyParts.Chest => Chest(Of(mix)),
            BodyParts.Breasts => Breasts(Of(mix).At),
            BodyParts.Butt => Butt(Of(mix)),
            BodyParts.Crotch => Crotch(Of(mix), 0.024f, 0.42f, 0.105f),
            BodyParts.PrivateParts => Crotch(Of(mix), 0.018f, 0.15f, 0.042f),
            // Up to right above the ankle.
            BodyParts.Feet => (Of(mix).Foot - 0.3f) / 10,
            _ => -1
        };

        Corner Of(LayerMesh.Mix mix) => mix.OfA >= 1 ? corners[mix.A] : corners[mix.A].Times(mix.OfA).And(corners[mix.B].Times(mix.OfB)).And(corners[mix.C].Times(mix.OfC));
    }

    private float WholeChest(Corner corner)
    {
        var (least, most) = _chest;
        if (least == most)
            return -1;

        var wide = 0.75f * MathF.Max(most.X, -least.X);
        var across = Smallest(0.015f, corner.At.Y - least.Y + 0.004f, most.Y - corner.At.Y + 0.004f, wide - MathF.Abs(corner.At.X), corner.At.Z - least.Z + 0.01f);
        // With a soft turn from one to the other.
        return -Smallest(0.004f, -Chest(corner), -across);
    }

    private float Breasts(Vector3 at)
    {
        var side = MathF.Abs(at.X);
        var from = new Vector2(side, at.Y) - _breast;
        from /= MathF.Max(from.Length(), 0.001f);
        var (up, down, inside, outside) = (MathF.Max(from.Y, 0), MathF.Max(-from.Y, 0), MathF.Max(-from.X, 0), MathF.Max(from.X, 0));
        var fold = Math.Clamp((inside * (1 - up)) + (down * (1 - outside)), 0, 1);
        fold *= fold * (3 - (2 * fold));
        // A bit more above too, where it starts slowly.
        var enough = float.Lerp(IsChest - (0.04f * up), IsFold, fold);
        // Both are never one.
        return MathF.Min((EvenAt(at).Chest - enough) / 10, side - 0.009f);
    }

    private float Chest(Corner corner)
    {
        var chest = Breasts(corner.At);
        // Where the breasts are near each other, also what is between them.
        var slice = (corner.At.Y / Slice) - 0.5f;
        var (low, high) = (GapIn((int)MathF.Floor(slice)), GapIn((int)MathF.Floor(slice) + 1));
        if (low is null && high is null)
            return chest;
        var (a, b) = (low ?? (0.1f, high!.Value.Front), high ?? (0.1f, low!.Value.Front));
        var part = slice - MathF.Floor(slice);
        var (gap, front) = (float.Lerp(a.Gap, b.Gap, part), float.Lerp(a.Front, b.Front, part));
        return corner.At.Z > front - 0.06f && MathF.Abs(corner.At.X) < gap + 0.01f ? MathF.Max(chest, _closed - gap) : chest;

        (float Gap, float Front)? GapIn(int number) => _gaps.TryGetValue(number, out var found) ? found : null;
    }

    /// <param name="wide">How far it goes to each side below, in metres.</param>
    /// <param name="wider">How much more that is for each metre up.</param>
    /// <param name="high">Up to where it goes, from where the legs meet.</param>
    private float Crotch(Corner corner, float wide, float wider, float high)
    {
        // Not evened out: the legs can touch here, and would get some of it.
        var bones = (corner.Crotch - 0.05f) / 10;
        if (Middle is not { } middle)
            return MathF.Max(bones, OnlyHips(corner));

        var from = (corner.At - middle) / Size;
        var side = MathF.Abs(from.X);
        // Like a triangle that gets wider to the top, but only in front. It ends where the legs start.
        wide += wider * MathF.Max(from.Y, 0) * Math.Clamp((from.Z + 0.01f) / 0.05f, 0, 1);
        var shape = Smallest(0.005f, wide - side, high - from.Y, from.Y + 0.006f - (0.3f * side), from.Z + 0.06f);
        return MathF.Max(bones, MathF.Min(shape, IsLow(corner)));
    }

    private float Butt(Corner corner)
    {
        // Only what is surely a part of it: its bones move some of the thigh and the side too, and the edge would be uneven there.
        var bones = (EvenAt(corner.At).Butt - 0.25f) / 10;
        if (Middle is not { } middle)
            return MathF.Max(bones, OnlyHips(corner));

        var from = (corner.At - middle) / Size;
        // From the side it is a box with very round corners, so its lower edge is a curve from the inner thigh to the hip.
        const float round = 0.05f;
        var (height, depth) = (MathF.Min(from.Y + 0.042f, 0.167f - from.Y), -0.028f - from.Z);
        var shape = height < round && depth < round ? round - new Vector2(round - height, round - depth).Length() : MathF.Min(height, depth);
        return MathF.Max(bones, MathF.Min(shape, IsLow(corner)));
    }

    /// <summary>Some clothes only show a bit of it, so nobody can say where the middle is. Then it is all that moves with the hips and a leg.</summary>
    private static float OnlyHips(Corner corner) => MathF.Min(corner.Hips - 0.3f, corner.LeftLeg + corner.RightLeg - 0.05f) / 10;

    /// <summary>So a hand next to the hips is not a part of them.</summary>
    private static float IsLow(Corner corner) => (corner.Hips + corner.LeftLeg + corner.RightLeg + corner.Crotch + corner.Butt - 0.5f) / 10;

    /// <summary>The smallest of them, but with round corners where two of them are nearly the same.</summary>
    private static float Smallest(float round, params ReadOnlySpan<float> all)
    {
        var sum = 0.0;
        foreach (var one in all)
            sum += Math.Exp(-Math.Clamp(one / round, -60, 60));
        return (float)(-round * Math.Log(sum));
    }

    /// <summary>How much the bones of each part move the skin around a place.</summary>
    private (float Chest, float Butt) EvenAt(Vector3 at)
    {
        var (x, y, z) = CubeOf(at);
        var (sum, chest, butt) = (0f, 0f, 0f);
        for (var i = 0; i < 27; i++)
        {
            foreach (var sample in _samples[(x + (i % 3) - 1, y + (i / 3 % 3) - 1, z + (i / 9) - 1)])
            {
                var near = 1 - (Vector3.DistanceSquared(sample.At, at) / (Around * Around));
                if (near <= 0)
                    continue;
                var share = near * near * sample.Area;
                (sum, chest, butt) = (sum + share, chest + (share * sample.Chest), butt + (share * sample.Butt));
            }
        }

        return sum > 0 ? (chest / sum, butt / sum) : default;
    }

    private static (int, int, int) CubeOf(Vector3 at) => ((int)MathF.Floor(at.X / Around), (int)MathF.Floor(at.Y / Around), (int)MathF.Floor(at.Z / Around));

    /// <summary>A corner, and how much each group of bones moves it, 1 for all of it.</summary>
    private readonly record struct Corner(Vector3 At, float Chest, float Hips, float LeftLeg, float RightLeg, float Crotch, float Butt, float Foot, float Male)
    {
        public Corner Times(float share) => new(At * share, Chest * share, Hips * share, LeftLeg * share, RightLeg * share, Crotch * share, Butt * share, Foot * share, Male * share);

        public Corner And(Corner other) => new(At + other.At, Chest + other.Chest, Hips + other.Hips, LeftLeg + other.LeftLeg, RightLeg + other.RightLeg, Crotch + other.Crotch, Butt + other.Butt, Foot + other.Foot, Male + other.Male);
    }

    private static Corner[] Read(ModelFile model, MeshData data)
    {
        var groups = Enumerable.Range(0, 256).Select(b => GroupOf(model.BoneIn(data.Table, b))).ToArray();
        var result = new Corner[data.Corners];
        var share = new float[9];
        for (var c = 0; c < data.Corners; c++)
        {
            Array.Clear(share);
            var all = 0;
            for (var i = 0; i < data.BonesOfCorner; i++)
            {
                var (bone, weight) = data.BoneOf(c, i);
                share[groups[bone]] += weight;
                all += weight;
            }

            for (var i = 0; i < share.Length; i++)
                share[i] /= Math.Max(all, 1);
            result[c] = new Corner(data.At(c), share[1], share[2], share[3], share[4], share[5] + share[8], share[6], share[7], share[8]);
        }

        return result;
    }

    private static int GroupOf(string? bone) => bone switch
    {
        null => 0,
        "j_kosi" => 2,
        "j_asi_a_l" => 3,
        "j_asi_a_r" => 4,
        _ when bone.Contains("mune", StringComparison.Ordinal) => 1,
        _ when CrotchBones.Any(c => bone.StartsWith(c, StringComparison.Ordinal)) => 5,
        _ when MaleBones.Any(c => bone.StartsWith(c, StringComparison.Ordinal)) => 8,
        _ when bone.Contains("shiri", StringComparison.Ordinal) => 6,
        // The ankle, the toes, and each toe on bodies with more bones.
        _ when bone.StartsWith("j_asi_d", StringComparison.Ordinal) || bone.StartsWith("j_asi_e", StringComparison.Ordinal) || bone.StartsWith("iv_asi_", StringComparison.Ordinal) => 7,
        _ => 0
    };
}
