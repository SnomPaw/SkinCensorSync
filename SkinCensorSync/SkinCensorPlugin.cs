using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace SkinCensorSync;

public sealed class SkinCensorPlugin : IDalamudPlugin
{
    /// <summary>Both do the same.</summary>
    private static readonly string[] CommandNames = ["/scs", "/censor"];

    private const string Name = "Skin Censor Sync";

    /// <summary>MareSempiterne is the internal name of PlayerSync.</summary>
    private static readonly string[] WorksWith = ["Penumbra", "MareSempiterne"];

    private readonly IDalamudPluginInterface _plugin;
    private readonly ICommandManager _commands;

    /// <summary>Another plugin may have one of them already, and that one must stay.</summary>
    private readonly List<string> _ours = [];

    private readonly IFramework _framework;
    private readonly WindowSystem _windows = new("SkinCensorSync");
    private readonly CensorWindow _window;
    private readonly IChatGui _chat;
    private readonly IPluginLog _log;

    /// <summary>What went into the log lately, for <see cref="Report"/>.</summary>
    private readonly Queue<string> _notes = [];

    /// <summary>What "log" copies, while it is put together in the background.</summary>
    private Task<string>? _report;
    private readonly Settings _settings;
    private readonly CensorCover _cover;
    private readonly CoverGame _game;

    private readonly string _versions;

    /// <summary>A command has nothing to show how it went, so that goes into the chat.</summary>
    private bool _tell;

    public SkinCensorPlugin(IDalamudPluginInterface plugin, ICommandManager commands, IFramework framework, IObjectTable objects, IClientState client,
        IDataManager data, IChatGui chat, IPluginLog log)
    {
        (_plugin, _commands, _framework, _chat, _log) = (plugin, commands, framework, chat, log);

        _settings = plugin.GetPluginConfig() as Settings ?? new Settings();
        _game = new CoverGame(plugin, objects, client, data);
        _cover = new CensorCover(_game, Note, () => Environment.TickCount64);
        if (_settings.On)
            // It was on, so with nothing chosen it is better to cover too much.
            _cover.Keep(_settings.Style is { Parts: BodyParts.None, Face: false } nothing ? nothing with { Parts = BodyParts.All } : _settings.Style);
        _cover.Remember(_settings.SkinKinds);
        _window = new CensorWindow(_cover, _game, _settings, () => plugin.SavePluginConfig(_settings));
        _windows.AddWindow(_window);

        foreach (var name in CommandNames)
        {
            var added = commands.AddHandler(name, new CommandInfo(OnCommand)
            {
                HelpMessage = $"Opens the window. {name} on covers your skin, and {name} off takes it off. {name} log copies what is needed when something looks wrong."
            });
            if (added)
                _ours.Add(name);
            else
                log.Warning($"{name} belongs to another plugin already.");
        }

        // So the window also says in group pose what is covered.
        plugin.UiBuilder.DisableGposeUiHide = true;
        plugin.UiBuilder.Draw += _windows.Draw;
        plugin.UiBuilder.OpenMainUi += _window.Toggle;
        plugin.UiBuilder.OpenConfigUi += _window.Toggle;
        framework.Update += OnUpdate;

        var versions = WorksWith.Select(name => plugin.InstalledPlugins.FirstOrDefault(p => p.InternalName == name && p.IsLoaded) is { } found
            ? $"{name} {found.Version}" : $"{name} not loaded").Prepend($"SkinCensorSync {GetType().Assembly.GetName().Version}");
        _versions = string.Join("; ", versions);
        Note($"Started: {_versions}.");
    }

    public void Dispose()
    {
        _framework.Update -= OnUpdate;
        // Without the plugin nobody could take it off.
        _cover.Close();
        _game.Dispose();
        _plugin.UiBuilder.Draw -= _windows.Draw;
        _plugin.UiBuilder.OpenMainUi -= _window.Toggle;
        _plugin.UiBuilder.OpenConfigUi -= _window.Toggle;
        foreach (var name in _ours)
            _commands.RemoveHandler(name);
        _windows.RemoveAllWindows();
    }

    private void OnCommand(string name, string words)
    {
        switch (words.Trim().ToLowerInvariant())
        {
            case "":
                _window.Toggle();
                return;
            case "log":
                Report();
                return;
            case "on" or "off" when _cover.Busy:
                _chat.Print("It is still working. Try it again in a moment.", Name);
                return;
            case "on":
                _cover.Cover(_settings.Style);
                break;
            case "off" when !_cover.On && !_cover.Wanted:
                if (!_settings.QuietChat)
                    _chat.Print("The layer is off already.", Name);
                return;
            case "off":
                _cover.Off();
                break;
            default:
                _chat.PrintError($"{name} opens the window. {name} on covers your skin, {name} off takes it off, {name} log copies what is needed when something looks wrong.", Name);
                return;
        }

        _tell = true;
    }

    private void Note(string text)
    {
        _log.Information(text);
        _notes.Enqueue($"{DateTime.Now:HH:mm:ss} {text}");
        if (_notes.Count > 40)
            _notes.Dequeue();
    }

    private void Report()
    {
        if (_report is not null)
            return;

        try
        {
            var (start, rest) = (string.Join('\n', [_versions, "", .. _notes, ""]), _cover.Describe());
            _report = Task.Run(() => $"{start}\n{string.Join('\n', rest())}\n");
        }
        catch (Exception ex)
        {
            _chat.PrintError($"It could not be put together: {ex.GetBaseException().Message}", Name);
        }
    }

    private void GiveReport()
    {
        if (_report is not { IsCompleted: true } done)
            return;

        _report = null;
        if (done.Exception is { } failed)
        {
            _chat.PrintError($"It could not be put together: {failed.GetBaseException().Message}", Name);
            return;
        }

        _log.Information(done.Result);
        ImGui.SetClipboardText(done.Result);
        _chat.Print("Copied. Paste it with Ctrl+V to whoever helps you. It has what you wear, but no names of people, mods or folders.", Name);
    }

    private void OnUpdate(IFramework framework)
    {
        _cover.Tick();
        GiveReport();
        if (_settings.On != _cover.Wanted || _settings.SkinKinds.Count != _cover.Kinds.Count)
        {
            (_settings.On, _settings.SkinKinds) = (_cover.Wanted, [.. _cover.Kinds]);
            _plugin.SavePluginConfig(_settings);
        }

        if (_cover.TakeNews() is { } news)
            _chat.PrintError(news, Name);
        if (!_tell || _cover.Busy)
            return;

        _tell = false;
        if (_cover.Failed)
            _chat.PrintError(_cover.Said, Name);
        else if (!_settings.QuietChat)
            _chat.Print(_cover.Said, Name);
    }
}
