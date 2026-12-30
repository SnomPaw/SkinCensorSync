using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace SkinCensorSync;

/// <summary>What <see cref="CensorCover"/> needs of the game and of Penumbra. All but <see cref="Read"/> only in the game's own thread.</summary>
public interface ICoverGame
{
    /// <summary>Why nothing can be done at this moment, or null.</summary>
    string? NotNow { get; }

    /// <summary>Null when you are not drawn right now.</summary>
    IReadOnlyList<WornModel>? Worn();

    Guid Collection();

    /// <summary>Whether something was changed in Penumbra since this was asked the last time, not counting what comes from here.</summary>
    bool TakeChanged();

    /// <summary>The file on the disk, or the same path when it is the game's own.</summary>
    string Resolve(string gamePath);

    /// <summary>From the disk or from the game; null when it is not there.</summary>
    byte[]? Read(string path);

    /// <summary>The changed glass shader that comes with the plugin.</summary>
    byte[] Shader();

    /// <summary>Where the files go. Sync plugins only send what is in Penumbra's mod folder.</summary>
    string Folder();

    void PutOn(Guid collection, Dictionary<string, string> files);
    void TakeOff(Guid collection);
    void Redraw();
}

/// <summary>
/// Makes the layer for what you wear and puts it on as a temporary mod of Penumbra. Nothing of your mods is changed. While it
/// works the layer from before stays on, and when it fails too. Until it is taken off it looks after itself: new clothes, another
/// collection or a changed model are covered again. A redraw alone does not need that, since the temporary mod stays.
/// </summary>
/// <param name="clock">In milliseconds.</param>
public sealed class CensorCover(ICoverGame game, Action<string> log, Func<long> clock)
{
    private const long LookEveryMs = 500;

    /// <summary>Clothes load one after the other, so it looks twice before it redraws you.</summary>
    private const long LookAgainMs = 200;

    /// <summary>Until you are drawn again nothing can be said.</summary>
    private const long AfterRedrawMs = 2000;

    private const long AfterErrorMs = 5000;

    private const string Bare = "not covered: ";
    private const string ItFailed = "It did not work:";

    /// <summary>How often the same thing is tried by itself. It redraws you each time, so there must be an end.</summary>
    private const int MostTries = 2;

    /// <summary>The skin of the game and of the two kinds of bodies that most clothes are made for. Others are known once they were worn.</summary>
    private static readonly string[] UsualKinds = ["a", "b", "bibo"];

    private static readonly TimeSpan KeepFiles = TimeSpan.FromDays(7);

    private readonly Dictionary<string, WornModel> _known = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _files = [];
    private Guid _collection;
    private Task<Made>? _making;
    private int _redrawIn;

    /// <summary>Layers that were made already, by the model they are for, so only new clothes take a moment. Only for <see cref="Make"/>.</summary>
    private readonly Dictionary<string, (string File, bool None, int? Bone, BodyParts Found)> _layers = [];

    /// <summary>The kinds of skin that were worn, also before the game was started: a body can have one of its own for a part of it.</summary>
    private readonly HashSet<string> _kinds = new(StringComparer.OrdinalIgnoreCase);

    private CensorStyle? _wanted;

    /// <summary>What the files were made from, by the game path.</summary>
    private Dictionary<string, string> _sources = [];

    /// <summary>When only some parts of the body are covered: which of them each model has. Those with none are not in it.</summary>
    private Dictionary<string, BodyParts> _found = [];

    /// <summary>The models that have no skin, or none of the parts to cover. Nothing is missing there.</summary>
    private HashSet<string> _without = [];

    /// <summary>What made it start by itself, when that was only something new to wear.</summary>
    private string[] _forThese = [];

    /// <summary>What you wore that could not be covered. It is not tried again by itself.</summary>
    private HashSet<string> _cannot = [];

    private long _nextLook;
    private long _changedAt = -1;
    private string? _seen;
    private string? _tried;
    private int _tries;
    private string? _told;
    private string? _news;

    /// <param name="Failed">What could not be covered, only for what you wear.</param>
    /// <param name="Cannot">The game paths of that.</param>
    /// <param name="Seen">The parts that can be seen on what you wear.</param>
    private sealed record Made(Guid Collection, Dictionary<string, string> Files, Dictionary<string, string> Sources, CensorStyle Style, int Models,
        IReadOnlyList<string> Failed, HashSet<string> Cannot, Dictionary<string, BodyParts> Found, HashSet<string> Without, BodyParts Seen)
    {
        /// <summary>For the log: what went wrong in a way that nobody thought of.</summary>
        public IReadOnlyList<string> Odd { get; init; } = [];
    }

    private sealed record Job(WornModel Model, string Source, bool Worn);

    public bool On => _files.Count > 0;

    /// <summary>Whether it looks after itself, from the first time it was put on until it is taken off.</summary>
    public bool Wanted => _wanted is not null;

    /// <summary>How the layer looks that is on now.</summary>
    public CensorStyle? Style { get; private set; }

    /// <summary>Which parts are covered on a model, or null when it is all of it.</summary>
    public BodyParts? PartsOn(string gamePath) => _found.TryGetValue(gamePath, out var parts) ? parts : null;

    /// <summary>Whether a model has none of the parts to cover, so it is left alone.</summary>
    public bool HasNone(string gamePath) => _without.Contains(gamePath);

    /// <summary>Whether the files are still being made in the background.</summary>
    public bool Making => _making is { IsCompleted: false };

    public bool Busy => _making is not null || _redrawIn > 0;

    /// <summary>What happened last, for the window.</summary>
    public string Said { get; private set; } = string.Empty;

    public bool Failed { get; private set; }

    /// <summary>Something that happened by itself and has to be known, once. For the chat, since the window may be closed.</summary>
    public string? TakeNews()
    {
        var news = _news;
        _news = null;
        return news;
    }

    public IReadOnlyCollection<string> Kinds => _kinds;

    public void Remember(IEnumerable<string> kinds) => _kinds.UnionWith(kinds);

    /// <summary>It was on when the game was closed, and is put on again as soon as you are there.</summary>
    public void Keep(CensorStyle style) => _wanted = style;

    public void Cover(CensorStyle style)
    {
        if (Busy)
            return;

        (_seen, _tried, _tries, _forThese) = (null, null, 0, []);
        Start(style);
    }

    private void Start(CensorStyle style)
    {
        try
        {
            if (game.NotNow is { } why)
            {
                Say(why, true);
                return;
            }

            if (game.Worn() is not { } all)
            {
                Say("You are not drawn right now. Try it again in a moment.", true);
                return;
            }

            var worn = all.Where(style.Covers).ToArray();
            foreach (var model in worn.Where(m => m.ProblemWith(style.Kind) is null))
                _known[model.GamePath] = model;
            var models = _known.Values.Where(m => style.Covers(m) && m.ProblemWith(style.Kind) is null).ToArray();
            if (models.Length == 0)
            {
                Say(style is { Parts: BodyParts.None, Face: false } ? "Nothing is chosen to cover. The arrow next to the cover button has what you can choose." : $"No skin of your {(style.Parts == BodyParts.None ? "face" : "body")} was found on you.", true);
                return;
            }

            var collection = game.Collection();
            var folder = game.Folder();
            _changedAt = -1;
            game.TakeChanged();
            var skins = style.StandIn ? SkinsLike(models) : [];
            var sources = Originals([.. models.Select(m => m.GamePath), .. skins]);
            if (sources.Any(s => IsIn(folder, s)))
            {
                Say("Penumbra is busy. Try it again in a moment.", true);
                return;
            }

            var problems = worn.Where(m => m.ProblemWith(style.Kind) is not null).ToArray();
            var on = worn.Select(m => m.GamePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var jobs = models.Zip(sources, (model, source) => new Job(model, source, on.Contains(model.GamePath))).ToArray();
            Say("Making the layer...");
            var real = skins.Zip(sources.Skip(models.Length)).ToDictionary(s => s.First, s => s.Second, StringComparer.OrdinalIgnoreCase);
            _making = Task.Run(() => Make(collection, folder, jobs, style, problems, real));
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>Every skin that new clothes could have: all kinds that are known, next to those that were worn.</summary>
    private string[] SkinsLike(WornModel[] models)
    {
        var worn = models.Where(m => !m.IsFace).SelectMany(m => m.Skins).ToArray();
        _kinds.UnionWith(worn.Select(s => SkinLayer.KindOf(WornSkin.NameOf(s))!));
        var kinds = _kinds.Concat(UsualKinds).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return [.. worn.SelectMany(s => kinds.Select(k => FolderOf(s) + SkinLayer.NameOfKind(WornSkin.NameOf(s), k))).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static string FolderOf(string gamePath) => gamePath[..(gamePath.LastIndexOf('/') + 1)];

    /// <summary>What Penumbra has without the layer. It changes that at once, so the layer is off and on again before anything is drawn.</summary>
    private string[] Originals(IReadOnlyList<string> paths)
    {
        if (On)
            game.TakeOff(_collection);
        try
        {
            return [.. paths.Select(game.Resolve)];
        }
        finally
        {
            if (On)
                game.PutOn(_collection, _files);
        }
    }

    public void Off()
    {
        if (Busy || (!On && !Wanted))
            return;

        try
        {
            if (game.NotNow is { } why)
            {
                Say(why, true);
                return;
            }

            var on = On;
            if (on)
                game.TakeOff(_collection);
            (_files, _wanted, _told, _found, _without) = ([], null, null, [], []);
            if (on)
                game.Redraw();
            Say("The layer is off.");
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>When the plugin goes: nobody could take the layer off after that. What is still being made is never put on.</summary>
    public void Close()
    {
        (_making, _redrawIn) = (null, 0);
        if (!On)
            return;

        try
        {
            game.TakeOff(_collection);
            _files = [];
            if (game.NotNow is null)
                game.Redraw();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>Every frame, in the game's own thread.</summary>
    public void Tick()
    {
        try
        {
            if (_redrawIn > 0 && --_redrawIn == 0)
            {
                _nextLook = clock() + AfterRedrawMs;
                game.Redraw();
            }

            if (!Busy && Wanted)
                Watch();
            if (_making is not { IsCompleted: true } done)
                return;

            _making = null;
            var made = done.GetAwaiter().GetResult();
            foreach (var odd in made.Odd)
                log($"Not expected: {odd}.");
            // New gloves, when only the chest is covered: nothing is different, so nobody has to be redrawn.
            if (On && !made.Style.StandIn && _forThese.Length > 0 && _forThese.All(made.Without.Contains) && made.Style == Style && made.Collection == _collection)
            {
                _without.UnionWith(_forThese);
                foreach (var path in _forThese)
                    _sources[path] = made.Sources[path];
                Say(TextOf(made), made.Failed.Count > 0);
                return;
            }

            if (On)
                game.TakeOff(_collection);
            _files = [];
            game.PutOn(made.Collection, made.Files);
            (_files, _sources, _collection, _redrawIn) = (made.Files, made.Sources, made.Collection, 5);
            (Style, _wanted, _cannot, _found, _without) = (made.Style, made.Style, made.Cannot, made.Found, made.Without);
            Say(TextOf(made), made.Failed.Count > 0);
            log($"The layer is on: {made.Models} models, {made.Failed.Count} of what is worn could not be covered. The look is {made.Style.Kind}{(made.Style.Parts == BodyParts.All ? string.Empty : made.Style.Parts == BodyParts.None ? ", only for the face" : $", only for {made.Style.Parts}, and there is {(made.Seen == BodyParts.All ? "none of it" : made.Seen)}")}.{string.Concat(made.Failed.Select(f => $" {f}."))}");
        }
        catch (Exception ex)
        {
            _making = null;
            Fail(ex);
        }
    }

    /// <summary>
    /// How everything is right now, for somebody who helps from far away. The first half is done at once, and what is given back takes a
    /// moment and can be done in the background.
    /// </summary>
    public Func<IEnumerable<string>> Describe()
    {
        var lines = new List<string>
        {
            $"on {On}, wanted {Wanted}, busy {Busy}, look {(Style ?? _wanted)?.ToString() ?? "none"}",
            $"said: {(Said.StartsWith(ItFailed, StringComparison.Ordinal) ? ItFailed : Said)}"
        };
        if (Busy || game.NotNow is not null || game.Worn() is not { } worn)
            return () => [.. lines, "what is worn cannot be looked at right now"];

        var sources = Originals([.. worn.Select(m => m.GamePath)]);
        var states = worn.Select(m => m.Covered ? PartsOn(m.GamePath) is { } parts ? $"covered: {parts}" : "covered" : HasNone(m.GamePath) ? "has nothing to cover" : Style?.Covers(m) != true ? "left alone" : m.Plain ? "in one color" : "not covered").ToArray();
        return () =>
        {
            for (var i = 0; i < worn.Count; i++)
            {
                var (model, modded) = (worn[i], WornSkin.IsOnDisk(sources[i]));
                lines.Add(string.Empty);
                lines.Add($"{model.Part}, {states[i]}, {(modded ? "modded" : "of the game")}: {model.GamePath}");
                if (model.Problem is not null)
                    lines.Add($"  {model.Problem}");
                var kinds = model.IsFace ? null : model.Skins.Select(s => SkinLayer.KindOf(WornSkin.NameOf(s))!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                lines.AddRange((TryRead(sources[i]) is { } data ? BodyReport.Of(data, kinds) : ["its file was not found"]).Select(l => $"  {l}"));
            }

            return lines;
        };
    }

    private byte[]? TryRead(string source)
    {
        try
        {
            return game.Read(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string TextOf(Made made)
    {
        var text = "The layer is on.";
        if (made.Style.Parts != BodyParts.All)
        {
            var hidden = made.Style.Parts & ~made.Seen & ~BodyParts.None;
            text = made.Seen == BodyParts.All && !made.Style.Face ? "The layer is on, but there is nothing to cover."
                : $"The layer is on, only on your {BodyFinder.Names(made.Seen, made.Style.Face)}.";
            // It could also be there and not be known, so this has to be said.
            if (hidden != BodyParts.All)
                text += $" No skin of your {BodyFinder.Names(hidden, and: "or")} was found on what you wear.";
        }

        return made.Failed.Count == 0 ? text : $"{text[..^1]}, but not everywhere. {string.Join(". ", made.Failed)}.";
    }

    /// <summary>Whether everything is still covered, and what to do when not.</summary>
    private void Watch()
    {
        var now = clock();
        if (now < _nextLook)
            return;

        _nextLook = now + LookEveryMs;
        try
        {
            if (game.TakeChanged())
                _changedAt = now;
            if (game.NotNow is not null || game.Worn() is not { } worn)
                return;

            // While the game changes what you wear, there can be nothing of your body for a moment.
            if (!worn.Any(_wanted!.Covers))
                return;

            var bare = worn.Where(m => !m.Covered && _wanted!.Covers(m) && !_without.Contains(m.GamePath)).ToArray();
            var missing = bare.Where(m => m.ProblemWith(_wanted!.Kind) is null && !_cannot.Contains(m.GamePath)).ToArray();
            var why = !On ? "it is not on"
                : game.Collection() != _collection ? "another collection"
                : !IsIn(game.Folder(), game.Resolve(_files.Keys.First(CensorMaterial.IsSignal))) ? "Penumbra forgot it"
                : missing.Length > 0 ? Bare + string.Join(", ", missing.Select(m => m.GamePath).Order(StringComparer.Ordinal))
                : null;
            // Several settings often change at once, like with a preset.
            var changed = _changedAt >= 0 && now - _changedAt >= LookAgainMs;
            if (changed)
            {
                _changedAt = -1;
                // It costs nothing when it still cannot be put on, and maybe now it can. Otherwise only when it is about our files:
                // some plugins change something all the time, and each try is a redraw.
                if (!On)
                    (_tried, _tries) = (null, 0);
                else if (why is null && SourcesChanged())
                    (why, _seen, _tried) = ("a mod changed", "a mod changed", null);
            }

            if (why is null)
            {
                (_seen, _tried, _tries) = (null, null, 0);
                TellBare(bare);
                return;
            }

            if (why != _seen)
            {
                (_seen, _nextLook) = (why, now + LookAgainMs);
                return;
            }

            if (why != _tried)
                (_tried, _tries) = (why, 0);
            if (_tries >= MostTries)
            {
                if (On)
                    TellBare(bare);
                else
                    Tell(why, $"Your skin is not covered. {Said}");
                return;
            }

            _tries++;
            _forThese = On && why.StartsWith(Bare, StringComparison.Ordinal) ? [.. missing.Select(m => m.GamePath)] : [];
            log($"Covering again by itself: {(missing.Length > 0 && On ? "something new is worn" : why)}.");
            Start(_wanted!);
        }
        catch (Exception)
        {
            // Penumbra is not there at the moment, for example while it is updated.
            _nextLook = now + AfterErrorMs;
        }
    }

    private bool SourcesChanged()
    {
        var paths = _sources.Keys.ToArray();
        return !paths.Zip(Originals(paths)).All(p => _sources[p.First] == StampOf(p.Second));
    }

    private void TellBare(WornModel[] bare)
    {
        if (bare.Length == 0)
            _told = null;
        else
            Tell(string.Join(", ", bare.Select(m => m.GamePath).Order(StringComparer.Ordinal)), TextOf(bare));

        static string TextOf(WornModel[] bare)
        {
            var (plain, open) = (bare.Where(m => m.Plain).ToArray(), bare.Where(m => !m.Plain).ToArray());
            return $"{(open.Length == 0 ? string.Empty : $"Not covered: {string.Join(", ", open.Select(m => m.Part))}. ")}{(plain.Length == 0 ? string.Empty : $"Only in one color: {string.Join(", ", plain.Select(m => m.Part))}. ")}The window says more.";
        }
    }

    private void Tell(string about, string text)
    {
        if (_told != about)
            (_told, _news) = (about, text);
    }

    /// <summary>The path of a file with when it was changed, since a mod can be changed without another path.</summary>
    private static string StampOf(string source) => File.Exists(source) ? $"{source}|{File.GetLastWriteTimeUtc(source).Ticks}" : source;

    /// <summary>In the background.</summary>
    /// <param name="skins">The skins that get a stand-in, with where the real ones are.</param>
    private Made Make(Guid collection, string folder, Job[] jobs, CensorStyle style, WornModel[] problems, Dictionary<string, string> skins)
    {
        var latex = style.Kind == CensorKind.Latex;

        Directory.CreateDirectory(folder);
        // Penumbra skips hidden folders when it looks for mods.
        File.SetAttributes(folder, File.GetAttributes(folder) | FileAttributes.Hidden);

        var signal = CensorMaterial.NewSignal();
        var files = new Dictionary<string, string> { [signal] = Save(folder, CensorMaterial.Texture4(latex ? CensorMaterial.FirstRow : 0), ".tex") };
        var skin = string.Empty;
        if (latex)
        {
            files[CensorMaterial.LatexNormal] = Save(folder, CensorMaterial.Texture4(CensorMaterial.Even), ".tex");
            files[CensorMaterial.LatexMask] = Save(folder, CensorMaterial.Texture4(CensorMaterial.Everything), ".tex");
            skin = style.Same ? FaceSkin(folder, files, style, signal) : Save(folder, CensorMaterial.MakeLatex(style, signal), ".mtrl");
        }

        var failed = problems.Select(m => $"{m.Part}: {m.ProblemWith(style.Kind)}").ToList();
        var cannot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var odd = new List<string>();
        var sources = new Dictionary<string, string>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var models = 0;
        var (found, without, seen) = (new Dictionary<string, BodyParts>(StringComparer.OrdinalIgnoreCase), new HashSet<string>(StringComparer.OrdinalIgnoreCase), BodyParts.All);

        // The skin itself is in one color then, also on clothes that nobody knows yet. What has a layer finds the real one under another name.
        var kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (skins.Count > 0)
        {
            files[CensorMaterial.LatexNormal] = Save(folder, CensorMaterial.Texture4(CensorMaterial.Even), ".tex");
            files[CensorMaterial.LatexMask] = Save(folder, CensorMaterial.Texture4(CensorMaterial.Everything), ".tex");
            files[CensorMaterial.PlainRow] = Save(folder, CensorMaterial.Texture4(CensorMaterial.FirstRow), ".tex");
            var plain = Save(folder, CensorMaterial.MakePlain(style), WornSkin.PlainEnding);
            foreach (var (path, source) in skins)
            {
                // Not every kind is there, and a mod can have a file that is gone.
                if (game.Read(source) is not { } data)
                    continue;
                files[path] = plain;
                files[FolderOf(path) + SkinLayer.RealNameOf(WornSkin.NameOf(path))] = WornSkin.IsOnDisk(source) ? source : Save(folder, data, ".mtrl");
                sources[path] = StampOf(source);
                kinds.Add(SkinLayer.KindOf(WornSkin.NameOf(path))!);
            }
        }

        foreach (var (model, source, worn) in jobs)
        {
            if (latex && !model.IsFace)
            {
                // The skin itself, wherever it is worn. So new clothes with the same skin have it at once.
                foreach (var path in model.Skins.Concat(model.Own))
                    files[path] = skin;
                models++;
                done.Add(model.GamePath);
                continue;
            }

            try
            {
                sources[model.GamePath] = StampOf(source);
                var key = $"{model.GamePath}|{sources[model.GamePath]}|{(latex ? "mask" : string.Join(',', model.Skins))}|{(model.IsFace ? BodyParts.All : style.Parts)}|{(model.IsFace ? string.Empty : string.Join(',', kinds.Order(StringComparer.Ordinal)))}";
                if (!_layers.TryGetValue(key, out var layer) || (layer.File.Length > 0 && !File.Exists(layer.File)))
                {
                    var data = game.Read(source) ?? throw new InvalidDataException("its file was not found");
                    var own = model.IsFace ? null : model.Skins.Select(s => SkinLayer.KindOf(WornSkin.NameOf(s))!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var layered = latex ? new SkinLayer.Layered(FaceMask.Make(data), null) : SkinLayer.Add(data, own, true, model.IsFace ? BodyParts.All : style.Parts);
                    // Without anything to cover it still has to find the real skin.
                    var (none, result) = (layered.Data.Length == 0, layered.Data);
                    if (kinds.Count > 0 && !model.IsFace)
                        result = SkinLayer.WithRealSkin(none ? data : result, kinds);
                    _layers[key] = layer = (result.Length == 0 ? string.Empty : Save(folder, result, ".mdl"), none, layered.Bone, layered.Found);
                }

                if (layer.None)
                {
                    if (layer.File.Length > 0)
                    {
                        File.SetLastWriteTimeUtc(layer.File, DateTime.UtcNow);
                        files[model.GamePath] = layer.File;
                    }

                    without.Add(model.GamePath);
                    done.Add(model.GamePath);
                    continue;
                }

                if (style.Parts != BodyParts.All && !model.IsFace)
                {
                    found[model.GamePath] = layer.Found;
                    if (worn)
                        seen |= layer.Found;
                }

                File.SetLastWriteTimeUtc(layer.File, DateTime.UtcNow);
                var material = latex ? FaceSkin(folder, files, style, signal) : Save(folder, CensorMaterial.Make(style, layer.Bone ?? 0, signal), ".mtrl");
                foreach (var path in model.Skins)
                    files[FolderOf(path) + SkinLayer.NameNextTo(WornSkin.NameOf(path), layer.Bone)] = material;
                files[model.GamePath] = layer.File;
                done.Add(model.GamePath);
                models++;
            }
            // Whatever is wrong with one model, the others still have to be covered.
            catch (Exception ex)
            {
                if (ex is not InvalidDataException)
                    odd.Add($"{model.Part}: {PlaceOf(ex)}");
                if (!worn)
                    continue;

                cannot.Add(model.GamePath);
                failed.Add($"{model.Part}: {(ex is InvalidDataException ? ex.Message : ex is IOException or UnauthorizedAccessException ? "its file could not be read or saved" : "there is something in it that was not expected")}");
            }
        }

        if ((models == 0 && without.Count == 0) || jobs.Where(j => j.Worn).All(j => !done.Contains(j.Model.GamePath)))
            throw new CannotCoverException($"Nothing you wear could be covered.{string.Concat(failed.Select(f => $" {f}."))}");

        // Always the own one, also when a mod has another. If that mod was turned off, the censor would go with it. Latex has a shader of the game.
        if (!latex)
            files[CensorMaterial.Shader] = Save(folder, style.NeedsColor ? ColorShader.Make(game.Shader()) : game.Shader(), ".shpk");

        CleanUp(folder, files.Values);
        return new Made(collection, files, sources, style, models, failed, cannot, found, without, seen) { Odd = odd };
    }

    /// <summary>The material of a face as latex, and what it needs. The body can have it too.</summary>
    private string FaceSkin(string folder, Dictionary<string, string> files, CensorStyle style, string signal)
    {
        var plain = game.Read(FaceLatex.Plain) ?? throw new InvalidDataException("the material of skin was not found in the game");
        files[FaceLatex.Normal] = Save(folder, CensorMaterial.Texture4(FaceLatex.Even), ".tex");
        files[FaceLatex.White] = Save(folder, CensorMaterial.Texture4(CensorMaterial.Everything), ".tex");
        files[FaceLatex.ShineOf(signal)] = Save(folder, CensorMaterial.Texture4(FaceLatex.Shine(style.Shine)), ".tex");
        return Save(folder, FaceLatex.Make(plain, style, signal), ".mtrl");
    }

    /// <summary>Named by what is in it, so the same layer is the same file and is only sent once.</summary>
    private static string Save(string folder, byte[] data, string ending)
    {
        var path = Path.Combine(folder, Convert.ToHexString(SHA1.HashData(data)).ToLowerInvariant() + ending);
        if (File.Exists(path) && new FileInfo(path).Length == data.Length)
        {
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            return path;
        }

        File.WriteAllBytes(path + ".new", data);
        File.Move(path + ".new", path, true);
        return path;
    }

    /// <summary>Only what this made itself, and not lately.</summary>
    private static void CleanUp(string folder, IEnumerable<string> used)
    {
        var keep = used.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f) is ".mdl" or ".mtrl" or ".tex" or ".shpk" or ".new" && !keep.Contains(f)))
        {
            try
            {
                if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > KeepFiles)
                    File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Something is still reading it. It goes another time.
            }
        }
    }

    private static bool IsIn(string folder, string path)
        => path.Replace('\\', '/').StartsWith(folder.Replace('\\', '/').TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

    private void Say(string text, bool failed = false) => (Said, Failed) = (text, failed);

    private void Fail(Exception ex)
    {
        Say(ex is CannotCoverException ? ex.Message : $"{ItFailed} {ex.GetBaseException().Message}", true);
        // A message of the system can have a folder in it, and that has names.
        log($"The layer could not be made: {(ex is CannotCoverException ? ex.Message : PlaceOf(ex))}.");
    }

    /// <summary>What went wrong and in which of our methods. No message and no line, since those can have folders in them.</summary>
    private static string PlaceOf(Exception ex)
    {
        var first = ex.GetBaseException();
        var ours = new StackTrace(first).GetFrames().Select(f => f.GetMethod()).Where(m => m?.DeclaringType?.Namespace == nameof(SkinCensorSync)).Take(2).Select(m => $"{m!.DeclaringType!.Name}.{m.Name}").ToArray();
        return ours.Length == 0 ? first.GetType().Name : $"{first.GetType().Name} in {string.Join(" from ", ours)}";
    }

    private sealed class CannotCoverException(string message) : Exception(message);
}
