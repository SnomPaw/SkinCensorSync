using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SkinCensorSync;

/// <summary>A model on you that shows skin, or your face.</summary>
/// <param name="GamePath">What the game asked for, whatever file it got.</param>
/// <param name="Skins">The game paths of its materials with skin, those of the body only. For a face all it has.</param>
/// <param name="Covered">Whether a layer with the changed glass shader is loaded in it.</param>
/// <param name="Problem">Why no layer can be made for it, or null.</param>
public sealed record WornModel(string Part, string GamePath, IReadOnlyList<string> Skins, bool Covered, string? Problem, bool IsFace = false)
{
    /// <summary>Skin with a material of the clothes. No layer can go over it, but it can become latex.</summary>
    public IReadOnlyList<string> Own { get; init; } = [];

    /// <summary>Whether its skin is the stand-in: all in one color, and never bare.</summary>
    public bool Plain { get; init; }

    public string? ProblemWith(CensorKind kind) => kind == CensorKind.Latex && !IsFace ? null : Problem;
}

/// <summary>Finds the models with skin of the body and the face in Penumbra's resource tree. Hair, the tail and the ears of Viera are left alone.</summary>
public static class WornSkin
{
    /// <summary>The folder for what is made here, in the mod folder of Penumbra.</summary>
    public const string FolderName = "Skin Censor Layer Files";

    /// <summary>How the name of the file of a stand-in ends, so it is not taken for latex.</summary>
    public const string PlainEnding = ".plain.mtrl";

    private const string SkinShader = "shader/sm5/shpk/skin.shpk";

    private static readonly (string Ending, string Part)[] Parts =
    [
        ("_top.mdl", "Body"), ("_dwn.mdl", "Legs"), ("_glv.mdl", "Hands"), ("_sho.mdl", "Feet"), ("_met.mdl", "Head"), ("_fac.mdl", "Face"),
        ("_ear.mdl", "Earrings"), ("_nek.mdl", "Necklace"), ("_wrs.mdl", "Bracelets"), ("_rir.mdl", "Right ring"), ("_ril.mdl", "Left ring")
    ];

    private const string Face = "/obj/face/";

    private static readonly string[] NotTheBody = [Face, "/obj/hair/", "/obj/tail/", "/obj/zear/"];

    public static List<WornModel> Read(JObject tree)
    {
        var worn = new List<WornModel>();
        foreach (var model in (tree["Nodes"] as JArray ?? []).OfType<JObject>().SelectMany(Models))
        {
            var materials = Children(model).Select(m => (Path: PathOf(m), Shaders: Children(m).ToArray(), IsOurs: IsOurs(m), IsPlain: IsOurs(m) && Text(m, "ActualPath").EndsWith(PlainEnding, StringComparison.OrdinalIgnoreCase))).ToArray();
            var shown = materials.Where(m => (m.Shaders.Any(s => Is(s, SkinShader)) || (m.IsOurs && !SkinLayer.IsLayer(NameOf(m.Path)))) && !NotTheBody.Any(n => m.Path.Contains(n, StringComparison.OrdinalIgnoreCase))).ToArray();
            var covered = materials.Any(m => SkinLayer.IsLayer(NameOf(m.Path))
                                             && (m.Shaders.Any(s => Is(s, CensorMaterial.Shader) && IsOnDisk(Text(s, "ActualPath"))) || (m.IsOurs && !m.Shaders.Any(s => Is(s, CensorMaterial.Shader)))));
            var path = PathOf(model);
            if (path.Contains(Face, StringComparison.OrdinalIgnoreCase))
            {
                var parts = materials.Select(m => m.Path).Where(m => m.Contains(Face, StringComparison.OrdinalIgnoreCase) && SkinLayer.KindOf(NameOf(m)) is not null && !SkinLayer.IsLayer(NameOf(m))).Distinct().ToArray();
                worn.Add(new WornModel("Face", path, parts, covered, parts.Length == 0 ? "its materials have names that are not known" : null, true));
                continue;
            }

            // Hair of the body is drawn like skin too, but as flat cards that a layer would turn into blocks.
            shown = [.. shown.Where(s => SkinLayer.KindOf(NameOf(s.Path))?.Contains("pube", StringComparison.OrdinalIgnoreCase) != true)];
            // With a stand-in, the real skin has another name. Everybody else only knows the usual one.
            var skins = shown.Select(s => s.Path[..^NameOf(s.Path).Length] + SkinLayer.UsualNameOf(NameOf(s.Path))).Distinct().ToArray();
            if (skins.Length == 0)
                continue;

            var body = skins.Where(s => s.Contains("/obj/body/", StringComparison.OrdinalIgnoreCase) && SkinLayer.KindOf(NameOf(s)) is not null).ToArray();
            // As latex, the skin itself is ours. All of it has to be.
            covered |= shown.All(s => s.IsOurs && !s.IsPlain && !SkinLayer.IsReal(NameOf(s.Path)));
            var problem = path.Length == 0 ? "Penumbra does not know which model it is"
                : body.Length < skins.Length ? "some of its skin has a material of its own"
                : null;
            worn.Add(new WornModel(PartOf(path), path, body, covered, problem) { Own = [.. skins.Except(body)], Plain = !covered && shown.All(s => s.IsPlain) });
        }

        return worn;
    }

    private static bool IsOurs(JObject node) => Text(node, "ActualPath").Replace('\\', '/').Contains($"/{FolderName}/", StringComparison.OrdinalIgnoreCase);

    public static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static IEnumerable<JObject> Models(JObject node)
        => PathOf(node).EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) ? [node] : Children(node).SelectMany(Models);

    private static IEnumerable<JObject> Children(JObject node) => (node["Children"] as JArray ?? []).OfType<JObject>();

    private static bool Is(JObject node, string gamePath) => string.Equals(Text(node, "GamePath"), gamePath, StringComparison.OrdinalIgnoreCase);

    /// <summary>A name for a model; never a path on the disk, since that has names of people and mods in it.</summary>
    private static string PartOf(string gamePath)
        => gamePath.Length == 0 ? "Unknown part" : Parts.FirstOrDefault(p => gamePath.EndsWith(p.Ending, StringComparison.OrdinalIgnoreCase)).Part ?? NameOf(gamePath);

    /// <summary>The game path of a node, or the one it was loaded from when that is the game's own.</summary>
    private static string PathOf(JObject node)
    {
        var (gamePath, actual) = (Text(node, "GamePath"), Text(node, "ActualPath"));
        // Penumbra writes some game paths with backslashes here, unlike everywhere else.
        return (gamePath.Length > 0 || IsOnDisk(actual) ? gamePath : actual).Replace('\\', '/');
    }

    /// <summary>Game paths are never rooted. Written out, since a path from Windows is not rooted for .NET elsewhere.</summary>
    public static bool IsOnDisk(string path)
        => path.Length > 2 && ((char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/') || path.StartsWith(@"\\", StringComparison.Ordinal));

    private static string Text(JObject node, string name) => node[name] is { Type: not JTokenType.Null } value ? value.ToString() : string.Empty;
}
