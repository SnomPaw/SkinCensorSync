namespace Dalamud.Configuration;

/// <summary>The settings need this of Dalamud and nothing else.</summary>
public interface IPluginConfiguration
{
    int Version { get; set; }
}
