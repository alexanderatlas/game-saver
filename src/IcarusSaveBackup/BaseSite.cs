using System.Text.Json.Serialization;

namespace IcarusSaveBackup;

internal enum BaseKind { Npc, Prebuilt, Player, Unknown }

internal sealed record BaseSite(BaseKind Kind, string Name = "")
{
    public static readonly BaseSite Unknown = new(BaseKind.Unknown);
    public static readonly BaseSite LikelyPlayer = new(BaseKind.Player);

    public static string Filter(BaseKind kind) => kind switch
    {
        BaseKind.Npc => "NPC base",
        BaseKind.Prebuilt => "Prebuilt",
        BaseKind.Player => "Player base (est.)",
        _ => "Unclassified"
    };

    [JsonIgnore]
    public string Label => string.IsNullOrEmpty(Name) ? Filter(Kind) : $"{Filter(Kind)} · {Name}";

    public static BaseSite FromName(string name) => name switch
    {
        "NPC_Farm" => new(BaseKind.Npc, "Farmer"),
        "DaisysOwner" => new(BaseKind.Prebuilt, "Daisy’s Owner"),
        "MoCave" => new(BaseKind.Prebuilt, "Mo Cave"),
        "MoTree" => new(BaseKind.Prebuilt, "Mo Tree"),
        "MoOutpost" => new(BaseKind.Prebuilt, "Mo Outpost"),
        "SolArctic" => new(BaseKind.Prebuilt, "Sol Arctic"),
        "SinotaiCamp" => new(BaseKind.Prebuilt, "Sinotai Camp"),
        "GH_RG_C_MiningPlatform" => new(BaseKind.Prebuilt, "Mining Platform"),
        "GH_RG_A_MiningOutpost" => new(BaseKind.Prebuilt, "Mining Outpost"),
        _ when name.StartsWith("NPC_", StringComparison.OrdinalIgnoreCase) =>
            new(BaseKind.Npc, name[4..].Replace('_', ' ')),
        _ => new(BaseKind.Prebuilt, name.Replace('_', ' '))
    };
}

public static partial class InventoryReader
{
    // IDs are local to a single prospect snapshot. Never assign a whole sector to one site.
    private sealed class SiteIndex
    {
        private readonly Dictionary<int, (string Class, BaseSite Site)> _members = [];
        private readonly HashSet<int> _buildingPieces = [];
        private readonly bool _incomplete;

        public SiteIndex(byte[] raw, List<ActorSpan> actors, TacticalMapData? map)
        {
            foreach (var actor in actors)
            {
                var data = raw.AsSpan(actor.Start, actor.End - actor.Start);
                var nameAt = data.IndexOf("PrebuiltStructureName\0"u8);
                if (nameAt < 0) continue;

                var p = actor.Start + nameAt + "PrebuiltStructureName\0"u8.Length;
                if (!ReadStringProperty(raw, ref p, actor.End, "NameProperty", out var name) ||
                    string.IsNullOrWhiteSpace(name) || name == "None")
                {
                    _incomplete = true;
                    continue;
                }
                var site = BaseSite.FromName(name);
                if (map != null && GridPosition(ReadTranslation(raw, actor.Start, actor.End)) is { } point)
                {
                    map.AddSite(TacticalMapData.Square(point), site);
                }

                // Each record stores the actor class and its numeric ID together.
                while (p < actor.End)
                {
                    var offset = raw.AsSpan(p, actor.End - p).IndexOf("RelevantActorClassName\0"u8);
                    if (offset < 0) break;
                    p += offset + "RelevantActorClassName\0"u8.Length;
                    if (!ReadStringProperty(raw, ref p, actor.End, "StrProperty", out var cls) ||
                        p + 4 > actor.End || !raw.AsSpan(p + 4, actor.End - p - 4).StartsWith("RelevantActorIcarusUID\0"u8))
                    {
                        _incomplete = true;
                        break;
                    }
                    p += 4 + "RelevantActorIcarusUID\0"u8.Length;
                    var id = ReadId(raw, ref p, actor.End);
                    if (id <= 0)
                    {
                        _incomplete = true;
                        continue;
                    }
                    if (!_members.TryAdd(id, (cls, site)) && _members[id] != (cls, site))
                    {
                        _members[id] = ("", BaseSite.Unknown);
                    }
                }
            }

            // A grid can contain many pieces. Exclude both prebuilt grids and individual
            // prebuilt pieces, even if the grid itself was not listed in the site record.
            foreach (var actor in actors)
            {
                if (actor.Class != "BP_Grid_Base_C") continue;
                var gridId = ActorId(raw, actor, "IcarusActorGUID\0"u8);
                if (gridId <= 0 || _members.ContainsKey(gridId)) continue;
                var p = actor.Start;
                ReadOnlySpan<byte> piece = "\u000a\0\0\0IcarusUID\0"u8;
                while (p < actor.End)
                {
                    var offset = raw.AsSpan(p, actor.End - p).IndexOf(piece);
                    if (offset < 0) break;
                    p += offset + piece.Length;
                    var id = ReadId(raw, ref p, actor.End);
                    if (id > 0 && !_members.ContainsKey(id)) _buildingPieces.Add(id);
                }
            }
        }

        public BaseSite Classify(byte[] raw, ActorSpan actor)
        {
            var id = ActorId(raw, actor, "IcarusActorGUID\0"u8);
            if (id <= 0) return BaseSite.Unknown;
            if (_members.TryGetValue(id, out var member))
            {
                return actor.Class == member.Class ? member.Site : BaseSite.Unknown;
            }
            if (_incomplete || actor.Class.StartsWith("BP_NPC_", StringComparison.Ordinal))
            {
                return BaseSite.Unknown;
            }
            var foundation = ActorId(raw, actor, "FoundationActorIcarusUID\0"u8);
            return _buildingPieces.Contains(foundation) ? BaseSite.LikelyPlayer : BaseSite.Unknown;
        }

        private static int ActorId(byte[] raw, ActorSpan actor, ReadOnlySpan<byte> tag)
        {
            var offset = raw.AsSpan(actor.Start, actor.End - actor.Start).IndexOf(tag);
            if (offset < 0) return 0;
            var p = actor.Start + offset + tag.Length;
            return ReadId(raw, ref p, actor.End);
        }

        private static int ReadId(byte[] raw, ref int p, int end) =>
            TryReadLenString(raw, ref p, out var type) && type == "IntProperty" &&
            TryReadIntValue(raw, ref p, out var id) && p <= end ? id : 0;

        private static bool ReadStringProperty(byte[] raw, ref int p, int end, string expected, out string value)
        {
            value = "";
            if (!TryReadLenString(raw, ref p, out var type) || type != expected || p + 9 > end) return false;
            p += raw[p + 8] == 0 ? 9 : 25;
            return p < end && TryReadLenString(raw, ref p, out value) && p <= end;
        }
    }
}
