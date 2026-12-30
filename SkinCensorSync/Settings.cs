using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Configuration;

namespace SkinCensorSync;

public sealed class Settings : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public CensorKind Kind { get; set; }

    /// <summary>Two sizes, since one is on the body and the other on the screen.</summary>
    public int Millimetres { get; set; } = 20;

    public int Pixels { get; set; } = 15;

    /// <summary>In front of the skin, in millimetres.</summary>
    public float Distance { get; set; } = 1.5f;

    public bool Face { get; set; }

    /// <summary>What of the body to cover. The face is apart from that.</summary>
    public BodyParts Parts { get; set; }

    /// <summary>Which of them comes back when the chest or the crotch is ticked again.</summary>
    public BodyParts ChestAs { get; set; } = BodyParts.Chest;

    public BodyParts CrotchAs { get; set; } = BodyParts.Crotch;

    /// <summary>Whether new clothes have skin in one color until their layer is ready, and not a bare one.</summary>
    public bool NoBareMoment { get; set; }

    /// <summary>The kinds of skin that were worn once, so those have no bare moment after the next start either.</summary>
    public List<string> SkinKinds { get; set; } = [];

    /// <summary>Of latex, in percent.</summary>
    public int Shine { get; set; } = 80;

    /// <summary>Whether the body has the latex of the face, when both are covered.</summary>
    public bool SameLatex { get; set; } = true;

    /// <summary>Whether the chat only gets what went wrong, and what was asked for with a command that has nothing else to show.</summary>
    public bool QuietChat { get; set; }

    /// <summary>Whether the layer is wanted: from the cover button until it is taken off, also when the game was closed in between.</summary>
    public bool On { get; set; }

    /// <summary>Like 0xRRGGBB.</summary>
    public int Color { get; set; }

    public bool OnBody => Kind is CensorKind.Blocks3D or CensorKind.Blur3D;
    public CensorStyle Style => new(Kind, Math.Clamp(OnBody ? Millimetres : Pixels, 2, 100), Math.Clamp(Distance, 0.5f, 30), Color & 0xFFFFFF, Face, Kind == CensorKind.Latex ? Math.Clamp(Shine, 0, 100) / 100f : 0,
        Kind == CensorKind.Latex && Face && SameLatex && Body != BodyParts.None, Body, NoBareMoment && Kind != CensorKind.Latex && Body != BodyParts.None);

    /// <summary>What of the body really is covered. Latex cannot be only on some of it.</summary>
    public BodyParts Body => Kind == CensorKind.Latex && Parts != BodyParts.None ? BodyParts.All : Parts;

    /// <summary>All of the body, or nothing of it.</summary>
    public void ToggleAll() => Parts = Body == BodyParts.All ? BodyParts.None : BodyParts.All;

    /// <summary>Whether this one was chosen. Not with all of the body, since that is instead of the parts.</summary>
    public bool Has(BodyParts part) => BodyFinder.GroupOf(part).Any(p => (Body & p) != 0);

    /// <summary>One part more or less, and for the chest and the crotch the one that was chosen of them. Instead of all of the body it is only that one.</summary>
    public void Toggle(BodyParts part)
    {
        var parts = Has(part) ? Without(part) : Without(part) | ChosenOf(part);
        Parts = parts == BodyParts.All ? BodyParts.None : parts;
    }

    /// <summary>This one of the chest or the crotch, and none of the others.</summary>
    public void Choose(BodyParts part)
    {
        if (BodyFinder.Chests.Contains(part))
            ChestAs = part;
        else if (BodyFinder.Crotches.Contains(part))
            CrotchAs = part;
        Parts = Without(part) | part;
    }

    private BodyParts Without(BodyParts part) => BodyFinder.GroupOf(part).Aggregate(Parts & ~BodyParts.None, (parts, one) => parts & ~one);

    public BodyParts ChosenOf(BodyParts part) => BodyFinder.Chests.Contains(part) ? ChestAs : BodyFinder.Crotches.Contains(part) ? CrotchAs : part;
}
