using System;
using System.Collections.Generic;
using System.IO;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Newtonsoft.Json.Linq;

namespace SkinCensorSync;

/// <summary>The layer in the real game. The only thing here that changes something: a temporary mod, and a redraw of yourself.</summary>
public sealed class CoverGame : ICoverGame, IDisposable
{
    private const string Tag = "SkinCensorLayer";

    /// <summary>Above the mods of the body and the clothes, or the layer would not be in what is shown.</summary>
    private const int Priority = 1_000_000;

    private readonly IObjectTable _objects;
    private readonly IClientState _client;
    private readonly IDataManager _data;
    private readonly ICallGateSubscriber<bool, ushort[], JObject?[]> _trees;
    private readonly ICallGateSubscriber<string, string> _resolve;
    private readonly ICallGateSubscriber<int, (bool Valid, bool Individual, (Guid Id, string Name) Effective)> _collectionOf;
    private readonly ICallGateSubscriber<string> _modFolder;
    private readonly ICallGateSubscriber<string, Guid, Dictionary<string, string>, string, int, int> _add;
    private readonly ICallGateSubscriber<string, Guid, int, int> _remove;
    private readonly ICallGateSubscriber<int, int, object?> _redraw;
    private readonly ICallGateSubscriber<int, Guid, string, bool, object?> _settingChanged;
    private bool _changed;

    /// <summary>Penumbra says it right away when we change something ourselves, and that is no news.</summary>
    private bool _ours;

    public CoverGame(IDalamudPluginInterface plugin, IObjectTable objects, IClientState client, IDataManager data)
    {
        (_objects, _client, _data) = (objects, client, data);
        _trees = plugin.GetIpcSubscriber<bool, ushort[], JObject?[]>("Penumbra.GetGameObjectResourceTrees.V5");
        _resolve = plugin.GetIpcSubscriber<string, string>("Penumbra.ResolvePlayerPath");
        _collectionOf = plugin.GetIpcSubscriber<int, (bool, bool, (Guid, string))>("Penumbra.GetCollectionForObject.V5");
        _modFolder = plugin.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        _add = plugin.GetIpcSubscriber<string, Guid, Dictionary<string, string>, string, int, int>("Penumbra.AddTemporaryMod.V5");
        _remove = plugin.GetIpcSubscriber<string, Guid, int, int>("Penumbra.RemoveTemporaryMod.V5");
        _redraw = plugin.GetIpcSubscriber<int, int, object?>("Penumbra.RedrawObject.V5");
        _settingChanged = plugin.GetIpcSubscriber<int, Guid, string, bool, object?>("Penumbra.ModSettingChanged.V5");
        _settingChanged.Subscribe(OnSettingChanged);
    }

    public string? NotNow => _objects.LocalPlayer is null ? "You are not in the game yet." : _client.IsGPosing ? "Not in group pose. Do it before you go in." : null;

    public IReadOnlyList<WornModel>? Worn() => _objects.LocalPlayer is null ? null
        : !_trees.HasFunction ? throw new InvalidOperationException("Penumbra is not running, or too old. Nothing can be covered without it.")
        : _trees.InvokeFunc(false, [0]) is [{ } tree] ? WornSkin.Read(tree) : null;

    public Guid Collection()
        => _collectionOf.InvokeFunc(0) is { Valid: true, Effective.Id: var id } && id != Guid.Empty ? id : throw new InvalidOperationException("Penumbra has no collection for you.");

    public string Resolve(string gamePath) => _resolve.InvokeFunc(gamePath);

    public byte[]? Read(string path) => !Path.IsPathRooted(path) ? _data.GetFile(path)?.Data : File.Exists(path) ? File.ReadAllBytes(path) : null;

    public byte[] Shader()
    {
        using var from = typeof(CoverGame).Assembly.GetManifestResourceStream("characterglass.shpk") ?? throw new InvalidOperationException("The shader is missing in the plugin.");
        var data = new byte[from.Length];
        from.ReadExactly(data);
        return data;
    }

    public string Folder() => Path.Combine(Mods(), WornSkin.FolderName);

    private string Mods() => _modFolder.InvokeFunc() is { Length: > 0 } mods && Directory.Exists(mods) ? mods : throw new InvalidOperationException("Penumbra has no mod folder.");

    public bool TakeChanged()
    {
        var changed = _changed;
        _changed = false;
        return changed;
    }

    public void PutOn(Guid collection, Dictionary<string, string> files) => Change(() => _add.InvokeFunc(Tag, collection, files, string.Empty, Priority), false);

    public void TakeOff(Guid collection) => Change(() => _remove.InvokeFunc(Tag, collection, Priority), true);

    public void Dispose() => _settingChanged.Unsubscribe(OnSettingChanged);

    // Whose collection it is does not matter: a wrong one only means a look for nothing.
    private void OnSettingChanged(int kind, Guid collection, string mod, bool inherited) => _changed |= !_ours;

    public void Redraw()
    {
        if (_objects.LocalPlayer is not null)
            _redraw.InvokeAction(0, 0);
    }

    /// <summary>0 is done and 1 is "nothing changed": Penumbra forgets temporary mods when it is loaded again, and collections can go.</summary>
    private void Change(Func<int> ask, bool anyIsFine)
    {
        int answer;
        _ours = true;
        try
        {
            answer = ask();
        }
        finally
        {
            _ours = false;
        }

        if (answer != 0 && !anyIsFine)
            throw new InvalidOperationException($"Penumbra said no (code {answer}).");
    }
}
