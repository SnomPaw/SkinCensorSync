using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace SkinCensorSync;

/// <summary>Covers your skin, and says which parts really are.</summary>
public sealed class CensorWindow : Window
{
    private const long LookEveryMs = 1000;

    private static readonly Vector4 Good = new(0.45f, 0.85f, 0.55f, 1);
    private static readonly Vector4 Bad = new(1f, 0.55f, 0.45f, 1);
    private static readonly Vector4 Grey = new(0.65f, 0.65f, 0.7f, 1);
    private static readonly string[] Kinds = ["Blocks, same size on your body", "Blocks, same size on the screen", "Blur, same size on your body", "Blur, same size on the screen", "Color", "Latex"];

    /// <summary>What is behind the three signs is how ImGui knows it, so it keeps its place with every version.</summary>
    private static readonly string Title = $"Skin Censor Sync by Snom & Chocomisu - v{typeof(CensorWindow).Assembly.GetName().Version?.ToString(3)}###SkinCensor";

    private readonly CensorCover _cover;
    private readonly ICoverGame _game;
    private readonly Settings _settings;
    private readonly Action _save;
    private IReadOnlyList<WornModel>? _worn;
    private string? _problem;
    private long _lookedAt = -LookEveryMs;

    /// <summary>The button in the title is not drawn with the rest, and a popup can only be opened there.</summary>
    private bool _openMore;

    public CensorWindow(CensorCover cover, ICoverGame game, Settings settings, Action save) : base(Title)
    {
        (_cover, _game, _settings, _save) = (cover, game, settings, save);
        Size = new Vector2(380, 400);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(290, 220), MaximumSize = new Vector2(900, 1200) };
        TitleBarButtons.Add(new TitleBarButton
        {
            Icon = FontAwesomeIcon.Cog,
            IconOffset = new Vector2(2f, 1.5f),
            Click = _ => _openMore = true,
            // Dalamud sorts those wrongly that are not above 0.
            Priority = 1,
            ShowTooltip = () => ImGui.SetTooltip("More settings")
        });
    }

    public override void Draw()
    {
        DrawMore();
        DrawLook();
        ImGui.Spacing();
        DrawButtons();
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        DrawWorn();
    }

    /// <summary>What is rarely needed, behind the button in the title.</summary>
    private void DrawMore()
    {
        if (_openMore)
            ImGui.OpenPopup("more");
        _openMore = false;
        if (!ImGui.BeginPopup("more"))
            return;

        var quiet = _settings.QuietChat;
        if (ImGui.Checkbox("Quiet chat", ref quiet))
        {
            _settings.QuietChat = quiet;
            _save();
        }

        Tip("No chat messages when everything went well.\nIt still says when something is not covered.");
        ImGui.BeginDisabled(_settings.Kind == CensorKind.Latex);
        var never = _settings.NoBareMoment;
        if (ImGui.Checkbox("No bare moment", ref never))
        {
            _settings.NoBareMoment = never;
            _save();
        }

        ImGui.EndDisabled();
        Tip(_settings.Kind == CensorKind.Latex
            ? "New clothes with the same skin are latex at once anyway."
            : "New clothes show skin in one color until their layer is ready, and not bare skin.\nIt is your color, or black for blocks and blur.\nPress the cover button once after you change this.\nOn your screen, others who have the same Penumbra collection as you can look like that too.");
        ImGui.EndPopup();
    }

    private void DrawLook()
    {
        ImGui.SetNextItemWidth(FieldWidth());
        if (ImGui.BeginCombo("Look", Kinds[(int)_settings.Kind]))
        {
            for (var i = 0; i < Kinds.Length; i++)
            {
                if (ImGui.Selectable(Kinds[i], i == (int)_settings.Kind))
                {
                    _settings.Kind = (CensorKind)i;
                    _save();
                }
            }

            ImGui.EndCombo();
        }

        if (_settings.Kind is CensorKind.Color or CensorKind.Latex)
        {
            var color = new Vector3((_settings.Color >> 16) & 255, (_settings.Color >> 8) & 255, _settings.Color & 255) / 255;
            ImGui.SetNextItemWidth(FieldWidth());
            if (ImGui.ColorEdit3("Color", ref color, ImGuiColorEditFlags.DisplayHex))
                _settings.Color = ((int)MathF.Round(color.X * 255) << 16) | ((int)MathF.Round(color.Y * 255) << 8) | (int)MathF.Round(color.Z * 255);
            if (ImGui.IsItemDeactivatedAfterEdit())
                _save();
            Tip("Type a hex color, or click the square to pick one.");
            if (_settings.Kind == CensorKind.Latex)
            {
                var shine = _settings.Shine;
                ImGui.SetNextItemWidth(FieldWidth());
                if (ImGui.SliderInt("Shine", ref shine, 0, 100, "%d %%", ImGuiSliderFlags.AlwaysClamp))
                    _settings.Shine = shine;
                if (ImGui.IsItemDeactivatedAfterEdit())
                    _save();
                Tip("0 is matte.");
            }
        }
        else
        {
            var size = _settings.OnBody ? _settings.Millimetres : _settings.Pixels;
            ImGui.SetNextItemWidth(FieldWidth());
            if (ImGui.SliderInt("Size", ref size, 5, 60, _settings.OnBody ? "%d mm" : "%d px", ImGuiSliderFlags.AlwaysClamp))
            {
                if (_settings.OnBody)
                    _settings.Millimetres = size;
                else
                    _settings.Pixels = size;
            }

            if (ImGui.IsItemDeactivatedAfterEdit())
                _save();
        }

        // Latex is the skin itself, so there is nothing in front of it.
        if (_settings.Kind != CensorKind.Latex)
        {
            var distance = _settings.Distance;
            ImGui.SetNextItemWidth(FieldWidth());
            if (ImGui.SliderFloat("Distance", ref distance, 0.5f, 30, "%.1f mm", ImGuiSliderFlags.AlwaysClamp | ImGuiSliderFlags.Logarithmic))
                _settings.Distance = MathF.Round(distance, 1);
            if (ImGui.IsItemDeactivatedAfterEdit())
                _save();
            Tip("How far the layer is in front of your skin.\nLower it when it covers straps or the edge of clothes.\nRaise it when bare skin comes through.\nAround 25 covers piercings and hair too.");
        }

        if (_settings is { Kind: CensorKind.Latex, Face: true, Body: BodyParts.All })
        {
            var same = _settings.SameLatex;
            if (ImGui.Checkbox("Match my body to my face", ref same))
            {
                _settings.SameLatex = same;
                _save();
            }

            Tip("Your body gets the same latex as your face, so your neck has no edge.\nWithout it your body shines more, but the color changes at your neck.");
        }
    }

    private void DrawButtons()
    {
        ImGui.BeginDisabled(_cover.Busy);
        var style = _settings.Style;
        var nothing = style is { Parts: BodyParts.None, Face: false };
        ImGui.BeginDisabled(nothing);
        if (ImGui.Button($"{TextOf(style)}###cover"))
            _cover.Cover(style);
        ImGui.EndDisabled();

        Tip("Makes the layer for what you wear now, and redraws you.\nWho is synced with you redraws you too.\nIt stays until you take it off: new clothes are covered by themselves.\nPress it again for another look.\nThe arrow is for your face, or only some parts of your body.");
        ImGui.SameLine(0, ImGuiHelpers.GlobalScale);
        DrawParts();
        ImGui.SameLine();
        ImGui.BeginDisabled(!_cover.On && !_cover.Wanted);
        if (ImGui.Button("Take it off"))
            _cover.Off();
        ImGui.EndDisabled();
        ImGui.EndDisabled();

        if (_cover.Said.Length > 0)
            Colored(_cover.Failed ? Bad : Grey, _cover.Said);
        if (!nothing && _cover is { On: true, Busy: false } && _cover.Style != _settings.Style)
            Colored(Grey, "Press the cover button again to get what you chose.");
    }

    /// <summary>The arrow next to the button, with what to cover.</summary>
    private void DrawParts()
    {
        if (ImGui.ArrowButton("##parts", ImGuiDir.Down))
            ImGui.OpenPopup("parts");
        Tip("What to cover.");

        if (!ImGui.BeginPopup("parts"))
            return;

        var all = _settings.Body == BodyParts.All;
        if (ImGui.Checkbox("All", ref all))
            Choose(_settings.ToggleAll);
        Tip("All skin of your body, also your arms, belly and legs. Your face is apart from that.\nClick a part below for only that one instead.");
        ImGui.Separator();
        var latex = _settings.Kind == CensorKind.Latex;
        ImGui.BeginDisabled(latex);
        Part("Chest", BodyParts.Chest);
        One("Whole chest", BodyParts.WholeChest, "Straight across, from the top of your breasts to below them.");
        One("Normal", BodyParts.Chest, "Your breasts, and what is between them.");
        One("Breasts only", BodyParts.Breasts, "Each of them, with nothing in between.");
        Part("Butt", BodyParts.Butt);
        Part("Crotch", BodyParts.Crotch);
        One("Whole crotch", BodyParts.Crotch, "Up to your belly.");
        One("Private parts", BodyParts.PrivateParts, "Only those, and as little around them as possible.");
        Part("Feet", BodyParts.Feet);
        ImGui.EndDisabled();
        ImGui.Separator();
        var face = _settings.Face;
        if (ImGui.Checkbox("Face", ref face))
            Choose(() => _settings.Face = !_settings.Face);
        Tip(latex
            ? "Your face becomes a closed mask without eyes and mouth. Expressions do not show.\nHair and glasses stay."
            : "All of it: skin, eyes, lashes, brows and mouth. Hair and glasses stay.");
        ImGui.EndPopup();

        void Part(string name, BodyParts part)
        {
            var some = _settings.Has(part);
            if (ImGui.Checkbox(name, ref some))
                Choose(() => _settings.Toggle(part));
            if (latex)
                Tip("Latex cannot be only on some parts of your body.");
        }

        // It is ticked with it, so one click is enough.
        void One(string name, BodyParts part, string tip)
        {
            ImGui.Indent();
            if (ImGui.RadioButton(name, _settings.ChosenOf(part) == part))
                Choose(() => _settings.Choose(part));
            ImGui.Unindent();
            Tip(latex ? "Latex cannot be only on some parts of your body." : tip);
        }

        void Choose(Action change)
        {
            change();
            _save();
        }
    }

    private void DrawWorn()
    {
        if (Environment.TickCount64 - _lookedAt >= LookEveryMs)
        {
            _lookedAt = Environment.TickCount64;
            try
            {
                (_worn, _problem) = (_game.Worn(), null);
            }
            catch (Exception ex)
            {
                (_worn, _problem) = (null, ex.GetBaseException().Message);
            }
        }

        if (_problem is not null)
            Colored(Bad, _problem);
        else if (_worn is null)
            Colored(Grey, "You are not drawn right now.");
        else if (_worn.Count == 0)
            Colored(Grey, "Nothing on you shows skin of your body.");

        // The game has several models for the body. Those that are the same in everything that is shown here are one line.
        foreach (var (part, covered, left, plain, why) in (_worn ?? []).Select(Shown).Distinct())
        {
            ImGui.TextColored(covered || plain ? Good : left ? Grey : Bad, covered ? "Covered" : left ? "Left alone" : plain ? "In one color" : "Not covered");
            ImGui.SameLine(110 * ImGuiHelpers.GlobalScale);
            ImGui.TextWrapped(part);
            if (why is not null)
                Colored(Grey, why);
        }
    }

    private (string Part, bool Covered, bool Left, bool Plain, string? Why) Shown(WornModel model)
    {
        var left = !model.Covered && (!_settings.Style.Covers(model) || _cover.HasNone(model.GamePath));
        var part = model.Covered && _cover.PartsOn(model.GamePath) is { } parts ? $"{model.Part}: only {BodyFinder.Names(parts)}" : model.Part;
        return (part, model.Covered, left, model.Plain && !left, left || model.Covered ? null : model.ProblemWith(_settings.Kind));
    }

    /// <summary>Room for the name next to it, also in a small window.</summary>
    private static float FieldWidth() => Math.Clamp(ImGui.GetContentRegionAvail().X - (70 * ImGuiHelpers.GlobalScale), 100 * ImGuiHelpers.GlobalScale, 240 * ImGuiHelpers.GlobalScale);

    /// <summary>What the button covers. When there is no room for all the names, only how many there are.</summary>
    private static string TextOf(CensorStyle style)
    {
        if (style is { Parts: BodyParts.None, Face: false })
            return "Choose what to cover";

        var text = $"Cover {(style.Parts != BodyParts.All ? BodyFinder.Names(style.Parts, style.Face) : style.Face ? "all and face" : "all")}";
        var look = ImGui.GetStyle();
        var others = ImGui.CalcTextSize("Take it off").X + ImGui.GetFrameHeight() + ImGuiHelpers.GlobalScale + look.ItemSpacing.X + (4 * look.FramePadding.X);
        return ImGui.CalcTextSize(text).X <= ImGui.GetContentRegionAvail().X - others ? text
            : $"Cover {BodyFinder.Each.Count(p => (style.Parts & p) != 0)} parts{(style.Face ? " and face" : string.Empty)}";
    }

    private static void Tip(string text)
    {
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(text);
    }

    private static void Colored(Vector4 color, string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }
}
