using System;
using System.Collections.Generic;
using System.Linq;
using Robust.Shared.Maths;
using Robust.Shared.Serialization.Markdown;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace RobustoClient.Systems.ESP;

public sealed class EspRegistry
{
    private readonly Dictionary<string, EspCategoryDefinition> _categories = new();

    public IReadOnlyCollection<EspCategoryDefinition> Categories => _categories.Values;

    internal const string DefaultConfig = @"
# rob-esp-version: 9
- id: OocName
  priority: 5
  color: ""#FFFFFF""
  textFormat: ""{PlayerName}""
  dock: Top
  conditions:
    customRule: [ ""IsAlive"" ]
    hasNotComponent: [ ""PAI"" ]

- id: AdminESP
  priority: 100
  color: ""#FF0000""
  textFormat: ""[!!! ADMIN !!!]""
  group: ""ICName""
  dock: Top
  conditions:
    prototypeContains: [ ""Admin"" ]

- id: GhostESP
  priority: 10
  color: ""#808080""
  textFormat: ""[GHOST] {EntityName}""
  group: ""ICName""
  dock: Top
  conditions:
    hasComponent: [ ""Ghost"" ]

- id: JobCommand
  priority: 85
  color: ""#FFD700""
  textFormat: ""[{JobTitle}] {EntityName}""
  group: ""ICName""
  dock: Top
  conditions:
    customRule: [ ""IsCommand"" ]
    hasNotComponent: [ ""PAI"" ]

- id: JobSecurity
  priority: 80
  color: ""#7070FF""
  textFormat: ""[{JobTitle}] {EntityName}""
  group: ""ICName""
  dock: Top
  conditions:
    customRule: [ ""IsSecurity"" ]
    hasNotComponent: [ ""PAI"" ]

- id: JobMedical
  priority: 70
  color: ""#70FF70""
  textFormat: ""[{JobTitle}] {EntityName}""
  group: ""ICName""
  dock: Top
  conditions:
    jobContains: [ ""Medical"", ""Doctor"" ]
    hasNotComponent: [ ""PAI"" ]

- id: JobEngineer
  priority: 60
  color: ""#FFFF70""
  textFormat: ""[{JobTitle}] {EntityName}""
  group: ""ICName""
  dock: Top
  conditions:
    jobContains: [ ""Engineer"" ]
    hasNotComponent: [ ""PAI"" ]

- id: DefaultAlive
  priority: 10
  color: ""#FFFFFF""
  textFormat: ""{EntityName}""
  group: ""ICName""
  dock: Top
  conditions:
    customRule: [ ""IsAlive"" ]
    hasNotComponent: [ ""PAI"" ]

- id: DefaultDeadPlayer
  priority: 9
  color: ""#A0A0A0""
  textFormat: ""[DEAD] {EntityName}""
  group: ""ICName""
  dock: Top
  conditions:
    customRule: [ ""IsDeadPlayer"" ]
    hasNotComponent: [ ""PAI"" ]

- id: MobName
  priority: 10
  color: ""#C8C8C8""
  textFormat: ""{EntityName}""
  feature: Mobs
  dock: Top
  conditions:
    customRule: [ ""IsNonPlayerMob"" ]

- id: AntagonistTag
  priority: 90
  color: ""#FF0000""
  textFormat: ""ANTAG""
  feature: Syndicate
  dock: Right
  conditions:
    customRule: [ ""IsAntag"" ]

- id: AntagonistKindTag
  priority: 91
  color: ""#FF0000""
  colorFrom: ""AntagonistColor""
  textFormat: ""{Antagonist}""
  feature: Syndicate
  dock: Right
  conditions:
    customRule: [ ""IsDetectedAntag"" ]

- id: CloneTag
  priority: 95
  color: ""#8FD8FF""
  textFormat: ""[CLONE?]""
  feature: Syndicate
  dock: Right
  conditions:
    customRule: [ ""IsClone"" ]

- id: ThiefTag
  priority: 92
  color: ""#C9A227""
  textFormat: ""[THIEF]""
  feature: Syndicate
  dock: Right
  conditions:
    customRule: [ ""IsThief"" ]

- id: ContrabandTag
  priority: 80
  color: ""#FFA500""
  textFormat: ""SUS""
  feature: Contraband
  dock: Right
  conditions:
    customRule: [ ""IsSus"" ]

- id: ImplantsTag
  priority: 70
  color: ""#FFFFFF""
  textFormat: ""{Implants}""
  dock: Right
  conditions:
    customRule: [ ""HasImplants"" ]

- id: HeldItems
  priority: 50
  color: ""#FFA500""
  textFormat: "">> {HeldItems} <<""
  feature: HeldItems
  dock: Bottom
  conditions:
    customRule: [ ""HasHeldItems"" ]
";

    /// <summary>Version of <see cref="DefaultConfig"/>, an older file on disk is rewritten from the default.</summary>
    internal const int ConfigVersion = 9;

    private const string ConfigVersionKey = "# rob-esp-version:";

    public EspRegistry()
    {
        LoadConfigs();
    }

    public void LoadConfigs()
    {
        try
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var dir = global::System.IO.Path.Combine(appData, "RobustoClient", "Configs");
            var file = global::System.IO.Path.Combine(dir, "esp.yml");

            if (!global::System.IO.Directory.Exists(dir))
            {
                global::System.IO.Directory.CreateDirectory(dir);
            }

            if (!global::System.IO.File.Exists(file))
            {
                global::System.IO.File.WriteAllText(file, DefaultConfig);
            }
            else if (!global::System.IO.File.ReadAllText(file)
                         .Contains($"{ConfigVersionKey} {ConfigVersion}"))
            {
                // Older or unstamped file: rewrite it so shipped category changes take effect.
                global::System.IO.File.WriteAllText(file, DefaultConfig);
            }

            var yamlString = global::System.IO.File.ReadAllText(file);
            LoadFromString(yamlString);
        }
        catch (Exception ex)
        {
            MarseyLogger.Warn($"[ESP] Failed to load ESP configs from disk: {ex}");
            // Fallback to default in memory if file reading fails
            LoadFromString(DefaultConfig);
        }
    }

    public void LoadFromString(string yamlString)
    {
        _categories.Clear();
        try
        {
            using var reader = new global::System.IO.StringReader(yamlString);
            var docs = DataNodeParser.ParseYamlStream(reader).ToList();
            if (docs.Count == 0) return;
            
            var root = docs[0].Root;
            if (root is not SequenceDataNode seq) return;

            foreach (var node in seq.Sequence)
            {
                if (node is MappingDataNode mapping)
                {
                    var def = ParseCategory(mapping);
                    if (def != null && !string.IsNullOrWhiteSpace(def.Id))
                        _categories[def.Id] = def;
                }
            }
        }
        catch (Exception ex)
        {
            MarseyLogger.Warn($"[ESP] Failed to parse ESP YAML: {ex}");
        }
    }

    private EspCategoryDefinition? ParseCategory(MappingDataNode mapping)
    {
        var def = new EspCategoryDefinition();

        if (mapping.TryGet("id", out ValueDataNode? idNode))
            def.Id = idNode.Value;

        if (mapping.TryGet("priority", out ValueDataNode? prioNode) && int.TryParse(prioNode.Value, out var prio))
            def.Priority = prio;

        if (mapping.TryGet("color", out ValueDataNode? colorNode))
            def.Color = ImGui.Theme.ThemeHex.TryParseColor(colorNode.Value, out var parsed) ? parsed : Color.White;

        if (mapping.TryGet("colorFrom", out ValueDataNode? colorFromNode))
            def.ColorFrom = colorFromNode.Value;

        if (mapping.TryGet("textFormat", out ValueDataNode? textNode))
            def.TextFormat = textNode.Value;

        if (mapping.TryGet("dock", out ValueDataNode? dockNode))
        {
            if (Enum.TryParse<EspDock>(dockNode.Value, true, out var dock))
                def.Dock = dock;
        }

        if (mapping.TryGet("group", out ValueDataNode? groupNode))
            def.Group = groupNode.Value;

        if (mapping.TryGet("feature", out ValueDataNode? featureNode))
        {
            if (Enum.TryParse<EspFeature>(featureNode.Value, true, out var feature))
                def.Feature = feature;
            else
                MarseyLogger.Warn($"[ESP] Unknown feature '{featureNode.Value}' on '{def.Id}', using Players.");
        }

        if (mapping.TryGet("conditions", out MappingDataNode? condMapping))
        {
            ParseList(condMapping, "hasComponent", def.Conditions.HasComponent);
            ParseList(condMapping, "hasNotComponent", def.Conditions.HasNotComponent);
            ParseList(condMapping, "prototypeContains", def.Conditions.PrototypeContains);
            ParseList(condMapping, "jobContains", def.Conditions.JobContains);
            ParseList(condMapping, "customRule", def.Conditions.CustomRule);
        }

        return def;
    }

    private void ParseList(MappingDataNode mapping, string key, List<string> target)
    {
        if (mapping.TryGet(key, out SequenceDataNode? seq))
        {
            foreach (var child in seq.Sequence)
            {
                if (child is ValueDataNode val)
                {
                    target.Add(val.Value);
                }
            }
        }
    }
}
