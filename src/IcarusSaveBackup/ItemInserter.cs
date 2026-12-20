using System.IO.Compression;
using System.Text.Json.Nodes;

namespace IcarusSaveBackup;

public sealed record InsertTargetChoice(
    string Id,
    string Place,
    int Used,
    int Capacity,
    int Free,
    bool Full)
{
    public string Display => Full
        ? $"{Place} · {Used}/{Capacity} · full"
        : $"{Place} · {Used}/{Capacity} · {Free} free";

    public override string ToString() => Display;
}

public sealed record InsertTargetList(IReadOnlyList<InsertTargetChoice> Choices, string? Error);

public sealed record StructureReport(
    bool RoundTripOk,
    bool SchemaChanged,
    string LiveFile,
    string Summary,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed);

public static class ItemInserter
{
    public static InsertTargetList ListLiveTargets(string watchFolder, ItemLoss loss)
    {
        try
        {
            var livePath = FindLiveProspect(watchFolder, loss);
            if (livePath is null)
            {
                return new InsertTargetList([],
                    $"Live prospect file was not found for {ProspectLabel(loss)}.");
            }

            var destRoot = UeSaveBlob.LoadJson(livePath);
            var destRaw = UeSaveBlob.ReadBlob(destRoot);
            var (destProps, _, _) = UeSaveBlob.Parse(destRaw);
            var choices = ToChoices(SortedTargets(destProps));
            if (choices.Count == 0)
            {
                return new InsertTargetList([],
                    $"No backpack or chest inventories were found in {Path.GetFileName(livePath)}.");
            }

            return new InsertTargetList(choices, null);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not list insert targets: {ex.Message}");
            return new InsertTargetList([], $"Could not read live containers: {ex.Message}");
        }
    }

    public static RestoreResult InsertIntoLive(
        string watchFolder,
        ItemLoss loss,
        string? targetId = null,
        bool acceptStructureChange = false) =>
        InsertIntoLive(watchFolder, [loss], targetId, acceptStructureChange);

    public static StructureReport InspectStructure(string watchFolder, IReadOnlyList<ItemLoss> losses)
    {
        if (losses.Count == 0)
        {
            return new StructureReport(false, false, "", "No items selected.", [], []);
        }

        try
        {
            var livePath = FindLiveProspect(watchFolder, losses[0]);
            if (livePath is null)
            {
                return new StructureReport(false, false, "", $"Live prospect file was not found for {ProspectLabel(losses[0])}.", [], []);
            }

            var destRoot = UeSaveBlob.LoadJson(livePath);
            var destRaw = UeSaveBlob.ReadBlob(destRoot);
            var (destProps, destTerm, destTrail) = UeSaveBlob.Parse(destRaw);
            var roundTrip = UeSaveBlob.Serialize(destProps, destTerm, destTrail);
            var roundTripOk = roundTrip.Length == destRaw.Length && roundTrip.AsSpan().SequenceEqual(destRaw);
            var liveSchema = CollectSchema(destProps);
            var backupSchema = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in losses.Select(loss => loss.LastSeenPath).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var json = ReadZipProspect(path, losses[0]);
                if (json is null)
                {
                    continue;
                }

                var sourceRoot = JsonNode.Parse(json);
                if (sourceRoot is null)
                {
                    continue;
                }

                var sourceRaw = UeSaveBlob.ReadBlob(sourceRoot);
                var (sourceProps, _, _) = UeSaveBlob.Parse(sourceRaw);
                backupSchema.UnionWith(CollectSchema(sourceProps));
            }

            var added = liveSchema.Except(backupSchema, StringComparer.Ordinal).OrderBy(item => item).ToList();
            var removed = backupSchema.Except(liveSchema, StringComparer.Ordinal).OrderBy(item => item).ToList();
            var changed = added.Count > 0 || removed.Count > 0;
            var summary = !roundTripOk
                ? "The live prospect blob does not round-trip through this app's save reader. Inserting would risk corrupting the file."
                : changed
                    ? "The live prospect's internal property layout differs from the backup (a game update can do this)."
                    : "Live prospect structure matches the backup layout.";
            return new StructureReport(roundTripOk, changed, Path.GetFileName(livePath), summary, added, removed);
        }
        catch (Exception ex)
        {
            return new StructureReport(false, false, "", $"Could not inspect save structure: {ex.Message}", [], []);
        }
    }

    public static RestoreResult InsertIntoLive(
        string watchFolder,
        IReadOnlyList<ItemLoss> losses,
        string? targetId = null,
        bool acceptStructureChange = false)
    {
        try
        {
            if (losses.Count == 0)
            {
                return new RestoreResult { Message = "No items selected." };
            }

            if (losses.Any(loss => !loss.CanInsert ||
                !string.Equals(loss.ProspectKey, losses[0].ProspectKey, StringComparison.OrdinalIgnoreCase)))
            {
                return new RestoreResult { Message = "Select only lost items from one prospect with available backups." };
            }

            if (GameProcess.IsIcarusRunning())
            {
                return new RestoreResult { Message = "Icarus is running. Close the game, then insert the items." };
            }

            var livePath = FindLiveProspect(watchFolder, losses[0]);
            if (livePath is null)
            {
                return new RestoreResult { Message = $"Live prospect file was not found for {ProspectLabel(losses[0])}." };
            }

            var liveTime = File.GetLastWriteTime(livePath);
            if (losses.Any(loss => loss.LiveTime != liveTime))
            {
                return new RestoreResult { Message = "The live prospect changed. Search again before inserting items." };
            }

            var destRoot = UeSaveBlob.LoadJson(livePath);
            var destRaw = UeSaveBlob.ReadBlob(destRoot);
            var (destProps, destTerm, destTrail) = UeSaveBlob.Parse(destRaw);
            var roundTrip = UeSaveBlob.Serialize(destProps, destTerm, destTrail);
            if (roundTrip.Length != destRaw.Length || !roundTrip.AsSpan().SequenceEqual(destRaw))
            {
                return new RestoreResult
                {
                    Message = "Could not safely edit the live prospect blob (parse round-trip failed). Live files were not changed."
                };
            }

            var report = InspectStructure(watchFolder, losses);
            if (report.SchemaChanged && !acceptStructureChange)
            {
                return new RestoreResult
                {
                    Message = report.Summary + " Confirm if you still want to insert."
                };
            }

            var copies = new List<List<UeProp>>();
            foreach (var group in losses.GroupBy(loss => loss.LastSeenPath, StringComparer.OrdinalIgnoreCase))
            {
                var sample = group.First();
                var sourceJson = ReadZipProspect(sample.LastSeenPath, sample);
                if (sourceJson is null)
                {
                    return new RestoreResult { Message = $"Could not read {sample.Prospect} from {sample.LastSeenZip}." };
                }

                var sourceRoot = JsonNode.Parse(sourceJson) ?? throw new InvalidDataException("Source prospect JSON is empty.");
                var sourceRaw = UeSaveBlob.ReadBlob(sourceRoot);
                var (sourceProps, _, _) = UeSaveBlob.Parse(sourceRaw);
                foreach (var items in group.GroupBy(loss => loss.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var taken = TakeSlots(sourceProps, items.Key, items.Sum(item => item.Quantity));
                    if (taken.Count == 0)
                    {
                        return new RestoreResult { Message = $"No {items.Key} stacks were found in {sample.LastSeenZip}." };
                    }

                    copies.AddRange(taken);
                }
            }

            var targets = SortedTargets(destProps);
            var target = PickTarget(targets, targetId);
            if (target is null)
            {
                return new RestoreResult { Message = "Live prospect has no storage container to receive the items." };
            }

            if (target.Full || target.Free < copies.Count)
            {
                return new RestoreResult
                {
                    Message = target.Full
                        ? $"{target.Place} is full ({target.Filled}/{target.Capacity}). Choose a container with free slots."
                        : $"{target.Place} has {target.Free} free slot(s); this insert needs {copies.Count}."
                };
            }

            if (!BlobRoundTrips(target.Blob))
            {
                return new RestoreResult
                {
                    Message = "Could not safely edit that container (actor blob round-trip failed). Live files were not changed."
                };
            }

            var beforeItems = CountItemStatic(destRaw);
            foreach (var slot in copies)
            {
                PrepareClone(slot, target.Array);
                target.Array.Elements!.Add(slot);
            }

            target.Array.ArrCount = target.Array.Elements!.Count;
            target.Array.Dirty = true;
            if (target.Blob is not null)
            {
                target.Blob.Dirty = true;
            }
            UeSaveBlob.FlushDecoded(destProps);
            var written = UeSaveBlob.Serialize(destProps, destTerm, destTrail);
            if (CountItemStatic(written) < beforeItems + copies.Count)
            {
                return new RestoreResult
                {
                    Message = "Insert aborted because the rewritten prospect would have fewer items than before. Live files were not changed."
                };
            }

            UeSaveBlob.WriteBlob(destRoot, written);

            var safety = CopyLiveFile(watchFolder, livePath);
            UeSaveBlob.SaveJson(livePath, destRoot);

            var names = string.Join(", ", losses.Select(loss => $"{loss.Quantity:N0} {loss.Name}"));
            var message = $"Inserted {copies.Count} stack(s) ({names}) into live {Path.GetFileName(livePath)} → {target.Place}." +
                (safety is null ? "" : $" Previous file copied to {safety}");
            AppLog.Info(message);
            return new RestoreResult { Success = true, SafetyFolder = safety, Message = message };
        }
        catch (Exception ex)
        {
            AppLog.Error("Item insert failed.", ex);
            return new RestoreResult { Message = $"Insert failed: {ex.Message}" };
        }
    }

    private static HashSet<string> CollectSchema(List<UeProp> props, string path = "", int depth = 0)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (depth > 14)
        {
            return set;
        }

        foreach (var prop in props)
        {
            var here = string.IsNullOrEmpty(path) ? prop.Name : $"{path}/{prop.Name}";
            var tag = string.IsNullOrWhiteSpace(prop.StructName)
                ? $"{here}:{prop.Type}"
                : $"{here}:{prop.Type}:{prop.StructName}";
            set.Add(tag);
            if (prop.Children is { Count: > 0 })
            {
                set.UnionWith(CollectSchema(prop.Children, here, depth + 1));
            }

            if (prop.Elements is { Count: > 0 })
            {
                set.UnionWith(CollectSchema(prop.Elements[0], here + "[]", depth + 1));
            }

            if (prop.Name == "BinaryData" && prop.Raw is { Length: >= 4 })
            {
                try
                {
                    var inner = UeSaveBlob.DecodeBinary(prop);
                    var cls = UeSaveBlob.AsName(UeSaveBlob.Field(inner, "ActorClassName")) ?? "BinaryData";
                    set.UnionWith(CollectSchema(inner, cls, depth + 1));
                }
                catch
                {
                    // Skip undecodable recorder blobs.
                }
            }
        }

        return set;
    }

    private sealed record SlotTarget(
        UeProp Array,
        UeProp? Blob,
        string Label,
        string Info,
        string Place,
        int InventoryId,
        int Filled,
        int Capacity,
        int Free,
        bool Full);

    private static List<List<UeProp>> TakeSlots(List<UeProp> props, string displayName, int count)
    {
        var hits = new List<List<UeProp>>();
        CollectSlots(props, "", hits, displayName);
        return hits.Take(Math.Max(1, count)).Select(slot => slot.Select(prop => prop.Clone()).ToList()).ToList();
    }

    private static void CollectSlots(List<UeProp> props, string label, List<List<UeProp>> hits, string? match)
    {
        foreach (var prop in props)
        {
            if (prop.Elements is not null)
            {
                foreach (var elem in prop.Elements)
                {
                    var item = UeSaveBlob.AsName(UeSaveBlob.Field(elem, "ItemStaticData"));
                    if (item is not null &&
                        (match is null || string.Equals(Humanize(item), match, StringComparison.OrdinalIgnoreCase)))
                    {
                        hits.Add(elem);
                    }

                    CollectSlots(elem, label, hits, match);
                }
            }

            if (prop.Children is not null)
            {
                CollectSlots(prop.Children, label, hits, match);
            }

            if (prop.Name == "BinaryData" && prop.Raw is { Length: >= 4 })
            {
                try
                {
                    var sub = UeSaveBlob.DecodeBinary(prop);
                    var nestedLabel = UeSaveBlob.AsName(UeSaveBlob.Field(sub, "ActorClassName")) ?? label;
                    CollectSlots(sub, nestedLabel, hits, match);
                }
                catch
                {
                    // Skip undecodable recorder blobs.
                }
            }
        }
    }

    private static List<SlotTarget> SortedTargets(List<UeProp> props)
    {
        var pouches = PlayerPouchIndexes(props);
        var options = new List<(int Score, SlotTarget Target)>();
        FindTargets(props, "", options, pouches);
        return options
            .Where(item => KeepTarget(item.Target))
            .OrderBy(item => item.Target.Full)
            .ThenByDescending(item => item.Score)
            .ThenBy(item => item.Target.Place, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(item => item.Target.Free)
            .Select(item => item.Target)
            .ToList();
    }

    private static SlotTarget? PickTarget(List<SlotTarget> targets, string? targetId)
    {
        if (targets.Count == 0)
        {
            return null;
        }

        if (int.TryParse(targetId, out var index) && index >= 0 && index < targets.Count)
        {
            return targets[index];
        }

        return targets[0];
    }

    private static List<InsertTargetChoice> ToChoices(List<SlotTarget> targets)
    {
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var choices = new List<InsertTargetChoice>(targets.Count);
        for (var i = 0; i < targets.Count; i++)
        {
            var place = targets[i].Place;
            seen.TryGetValue(place, out var copies);
            seen[place] = copies + 1;
            if (copies > 0)
            {
                place += $" #{copies + 1}";
            }

            choices.Add(new InsertTargetChoice(
                i.ToString(),
                place,
                targets[i].Filled,
                targets[i].Capacity,
                targets[i].Free,
                targets[i].Full));
        }

        return choices;
    }

    private static void FindTargets(
        List<UeProp> props,
        string label,
        List<(int Score, SlotTarget Target)> options,
        HashSet<int> playerPouches,
        UeProp? blob = null)
    {
        foreach (var prop in props)
        {
            if (prop.Name == "SavedInventoryContainers" && prop.Elements is not null)
            {
                foreach (var container in prop.Elements)
                {
                    AddContainer(container, label, blob, playerPouches, options);
                }
            }

            if (prop.Name == "SavedInventories" &&
                prop.Elements is not null &&
                !label.Contains("InventoryContainerManager", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var inventory in prop.Elements)
                {
                    AddInventory(inventory, label, blob, playerPouches, options);
                }
            }

            if (prop.Children is not null)
            {
                FindTargets(prop.Children, label, options, playerPouches, blob);
            }

            if (prop.Elements is not null &&
                prop.Name is not "SavedInventories" and not "SavedInventoryContainers" and not "Slots")
            {
                foreach (var elem in prop.Elements)
                {
                    FindTargets(elem, label, options, playerPouches, blob);
                }
            }

            if (prop.Name == "BinaryData" && prop.Raw is { Length: >= 4 })
            {
                try
                {
                    var sub = UeSaveBlob.DecodeBinary(prop);
                    var nested = UeSaveBlob.AsName(UeSaveBlob.Field(sub, "ActorClassName")) ?? label;
                    FindTargets(sub, nested, options, playerPouches, prop);
                }
                catch
                {
                    // Skip undecodable recorder blobs.
                }
            }
        }
    }

    private static void AddContainer(
        List<UeProp> container,
        string label,
        UeProp? blob,
        HashSet<int> playerPouches,
        List<(int Score, SlotTarget Target)> options)
    {
        var save = UeSaveBlob.Field(container, "InventorySaveData");
        var slots = save?.Children is { } children ? UeSaveBlob.Field(children, "Slots") : null;
        if (slots?.Elements is null)
        {
            return;
        }

        var info = UeSaveBlob.AsName(UeSaveBlob.Field(container, "InventoryInfo")) ?? "";
        var index = UeSaveBlob.AsInt(UeSaveBlob.Field(container, "InventoryIndex")) ?? -1;
        AddSlotTarget(slots, blob, label, info, index, playerPouches, options);
    }

    private static void AddInventory(
        List<UeProp> inventory,
        string label,
        UeProp? blob,
        HashSet<int> playerPouches,
        List<(int Score, SlotTarget Target)> options)
    {
        var slots = UeSaveBlob.Field(inventory, "Slots");
        if (slots?.Elements is null)
        {
            return;
        }

        var info = UeSaveBlob.AsName(UeSaveBlob.Field(inventory, "InventoryInfo")) ?? "";
        var id = UeSaveBlob.AsInt(UeSaveBlob.Field(inventory, "InventoryID")) ?? 0;
        AddSlotTarget(slots, blob, label, info, id, playerPouches, options);
    }

    private static void AddSlotTarget(
        UeProp slots,
        UeProp? blob,
        string label,
        string info,
        int inventoryId,
        HashSet<int> playerPouches,
        List<(int Score, SlotTarget Target)> options)
    {
        var filled = slots.Elements!.Count(elem => UeSaveBlob.Field(elem, "ItemStaticData") is not null);
        var occupied = OccupiedLocations(slots);
        var known = KnownCapacity(label, info, inventoryId);
        var capacity = Math.Max(known ?? 0, occupied.Count == 0 ? filled : occupied.Max() + 1);
        capacity = Math.Max(capacity, filled);
        var free = Math.Max(0, capacity - filled);
        var full = known is int cap && filled >= cap && free == 0;
        var place = PlaceName(label, info, inventoryId, playerPouches);
        var target = new SlotTarget(slots, blob, label, info, place, inventoryId, filled, capacity, free, full);
        options.Add((ScoreTarget(target), target));
    }

    private static HashSet<int> OccupiedLocations(UeProp slots)
    {
        var used = new HashSet<int>();
        foreach (var elem in slots.Elements ?? [])
        {
            if (UeSaveBlob.AsInt(UeSaveBlob.Field(elem, "Location")) is { } index)
            {
                used.Add(index);
            }
        }

        return used;
    }

    private static HashSet<int> PlayerPouchIndexes(List<UeProp> props)
    {
        var ids = new HashSet<int>();
        CollectPouchLinks(props, "", ids);
        return ids;
    }

    private static void CollectPouchLinks(List<UeProp> props, string label, HashSet<int> ids)
    {
        var player = label.Contains("PlayerCharacter", StringComparison.OrdinalIgnoreCase);
        foreach (var prop in props)
        {
            if (player && prop.Name == "SavedInventories" && prop.Elements is not null)
            {
                foreach (var inventory in prop.Elements)
                {
                    var slots = UeSaveBlob.Field(inventory, "Slots");
                    foreach (var elem in slots?.Elements ?? [])
                    {
                        var dyn = UeSaveBlob.Field(elem, "DynamicData");
                        foreach (var pair in dyn?.Elements ?? [])
                        {
                            if (UeSaveBlob.AsInt(UeSaveBlob.Field(pair, "Index")) == 13 &&
                                UeSaveBlob.AsInt(UeSaveBlob.Field(pair, "Value")) is { } linked &&
                                linked >= 0)
                            {
                                ids.Add(linked);
                            }
                        }
                    }
                }
            }

            if (prop.Children is not null)
            {
                CollectPouchLinks(prop.Children, label, ids);
            }

            if (prop.Elements is not null && prop.Name is not "SavedInventories" and not "Slots")
            {
                foreach (var elem in prop.Elements)
                {
                    CollectPouchLinks(elem, label, ids);
                }
            }

            if (prop.Name == "BinaryData" && prop.Raw is { Length: >= 4 })
            {
                try
                {
                    var sub = UeSaveBlob.DecodeBinary(prop);
                    var nested = UeSaveBlob.AsName(UeSaveBlob.Field(sub, "ActorClassName")) ?? label;
                    CollectPouchLinks(sub, nested, ids);
                }
                catch
                {
                    // Skip undecodable recorder blobs.
                }
            }
        }
    }

    private static bool KeepTarget(SlotTarget target)
    {
        if (IsEquipment(target.Info) || IsAttachment(target.Info))
        {
            return false;
        }

        var player = target.Label.Contains("PlayerCharacter", StringComparison.OrdinalIgnoreCase);
        if (player && target.InventoryId is 4 or 11 or 12)
        {
            return false;
        }

        return IsPouchInfo(target.Info) ||
               player ||
               target.Label.Contains("Cupboard", StringComparison.OrdinalIgnoreCase) ||
               target.Label.Contains("Crate", StringComparison.OrdinalIgnoreCase) ||
               target.Label.Contains("IceBox", StringComparison.OrdinalIgnoreCase) ||
               target.Label.Contains("Storage", StringComparison.OrdinalIgnoreCase);
    }

    private static int ScoreTarget(SlotTarget target)
    {
        if (target.Place.StartsWith("Player backpack", StringComparison.OrdinalIgnoreCase))
        {
            return 100;
        }

        if (target.Place.StartsWith("Player extra", StringComparison.OrdinalIgnoreCase))
        {
            return 90;
        }

        if (target.Place.StartsWith("Player pouch", StringComparison.OrdinalIgnoreCase) ||
            target.Place.StartsWith("Player seed", StringComparison.OrdinalIgnoreCase) ||
            target.Place.StartsWith("Player medicine", StringComparison.OrdinalIgnoreCase) ||
            target.Place.StartsWith("Player tackle", StringComparison.OrdinalIgnoreCase))
        {
            return 85;
        }

        if (target.Place.StartsWith("Player quickbar", StringComparison.OrdinalIgnoreCase))
        {
            return 70;
        }

        if (target.Place.Contains("Cupboard", StringComparison.OrdinalIgnoreCase) ||
            target.Place.Contains("Crate", StringComparison.OrdinalIgnoreCase) ||
            target.Place.Contains("IceBox", StringComparison.OrdinalIgnoreCase))
        {
            return 20;
        }

        if (IsPouchInfo(target.Info))
        {
            return 15;
        }

        return 1;
    }

    private static int? KnownCapacity(string label, string info, int inventoryId)
    {
        if (info.Contains("Seed_Pouch_T2", StringComparison.OrdinalIgnoreCase))
        {
            return 30;
        }

        if (info.Contains("Seed_Pouch", StringComparison.OrdinalIgnoreCase) ||
            info.Contains("Pouch_Generic", StringComparison.OrdinalIgnoreCase) ||
            info.Contains("Pouch", StringComparison.OrdinalIgnoreCase))
        {
            return 20;
        }

        if (info.Contains("Medicine", StringComparison.OrdinalIgnoreCase) ||
            info.Contains("Tackle", StringComparison.OrdinalIgnoreCase))
        {
            return 12;
        }

        var player = label.Contains("PlayerCharacter", StringComparison.OrdinalIgnoreCase);
        if (player)
        {
            return inventoryId switch
            {
                2 => 10,
                3 => 40,
                5 => 10,
                _ => null
            };
        }

        if (label.Contains("Metal_Cupboard_Small", StringComparison.OrdinalIgnoreCase))
        {
            return 25;
        }

        if (label.Contains("Metal_Cupboard", StringComparison.OrdinalIgnoreCase))
        {
            return 60;
        }

        if (label.Contains("Wood_Cupboard_Small", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("Interior_Wood_Cupboard_Small", StringComparison.OrdinalIgnoreCase))
        {
            return 25;
        }

        if (label.Contains("Wood_Cupboard", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("Interior_Wood_Cupboard", StringComparison.OrdinalIgnoreCase))
        {
            return 50;
        }

        if (label.Contains("IceBox", StringComparison.OrdinalIgnoreCase) ||
            label.Contains("Crate", StringComparison.OrdinalIgnoreCase))
        {
            return 20;
        }

        return null;
    }

    private static string PlaceName(string label, string info, int inventoryId, HashSet<int> playerPouches)
    {
        var player = label.Contains("PlayerCharacter", StringComparison.OrdinalIgnoreCase);
        if (player)
        {
            return inventoryId switch
            {
                2 => "Player quickbar",
                3 => "Player backpack",
                5 => "Player extra",
                _ => string.IsNullOrWhiteSpace(info) ? "Player inventory" : $"Player · {info.Replace('_', ' ')}"
            };
        }

        if (IsPouchInfo(info))
        {
            var kind = PouchKind(info);
            return playerPouches.Contains(inventoryId) ? $"Player {kind}" : $"Base {kind}";
        }

        var host = string.IsNullOrWhiteSpace(label) ? "container" : Friendly(label);
        if (!string.IsNullOrWhiteSpace(info) &&
            !host.Contains(info.Replace('_', ' '), StringComparison.OrdinalIgnoreCase))
        {
            return $"{host} · {info.Replace('_', ' ')}";
        }

        return host;
    }

    private static string PouchKind(string info)
    {
        if (info.Contains("Seed_Pouch_T2", StringComparison.OrdinalIgnoreCase))
        {
            return "seed pouch T2";
        }

        if (info.Contains("Seed_Pouch", StringComparison.OrdinalIgnoreCase))
        {
            return "seed pouch";
        }

        if (info.Contains("Medicine", StringComparison.OrdinalIgnoreCase))
        {
            return "medicine bag";
        }

        if (info.Contains("Tackle", StringComparison.OrdinalIgnoreCase))
        {
            return "tackle box";
        }

        if (info.Contains("Red", StringComparison.OrdinalIgnoreCase))
        {
            return "red pouch";
        }

        if (info.Contains("Blue", StringComparison.OrdinalIgnoreCase))
        {
            return "blue pouch";
        }

        if (info.Contains("Green", StringComparison.OrdinalIgnoreCase))
        {
            return "green pouch";
        }

        return "pouch";
    }

    private static bool IsPouchInfo(string info) =>
        info.Contains("Pouch", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Medicine_Bag", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Tackle_Box", StringComparison.OrdinalIgnoreCase);

    private static bool IsAttachment(string info) =>
        info.Contains("Attachment", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Ammo", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Fishing_Rod", StringComparison.OrdinalIgnoreCase);

    private static bool IsEquipment(string info) =>
        info.Contains("Equipment", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Suit", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Head", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Feet", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Arms", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Legs", StringComparison.OrdinalIgnoreCase) ||
        info.Contains("Body", StringComparison.OrdinalIgnoreCase);

    private static bool BlobRoundTrips(UeProp? blob)
    {
        if (blob?.Raw is not { Length: >= 4 } || blob.Decoded is null)
        {
            return true;
        }

        var body = blob.Raw[4..];
        var decoded = blob.Decoded.Value;
        var written = UeSaveBlob.Serialize(decoded.Props, decoded.Terminated, decoded.Trailing);
        return written.AsSpan().SequenceEqual(body);
    }

    private static int CountItemStatic(byte[] raw)
    {
        ReadOnlySpan<byte> needle = "ItemStaticData\0"u8;
        var count = 0;
        var offset = 0;
        while (offset < raw.Length)
        {
            var found = raw.AsSpan(offset).IndexOf(needle);
            if (found < 0)
            {
                break;
            }

            count++;
            offset += found + needle.Length;
        }

        return count;
    }

    private static void PrepareClone(List<UeProp> slot, UeProp array)
    {
        var guid = UeSaveBlob.Field(slot, "ItemGuid");
        if (guid is not null)
        {
            UeSaveBlob.SetName(guid, Guid.NewGuid().ToString("N").ToUpperInvariant());
        }

        var location = UeSaveBlob.Field(slot, "Location");
        if (location is not null && array.Elements is not null)
        {
            var used = new HashSet<int>();
            foreach (var elem in array.Elements)
            {
                if (UeSaveBlob.AsInt(UeSaveBlob.Field(elem, "Location")) is { } index)
                {
                    used.Add(index);
                }
            }

            var next = 0;
            while (used.Contains(next))
            {
                next++;
            }

            UeSaveBlob.SetInt(location, next);
        }

        var dyn = UeSaveBlob.Field(slot, "DynamicData");
        if (dyn?.Elements is null)
        {
            return;
        }

        foreach (var pair in dyn.Elements)
        {
            var index = UeSaveBlob.AsInt(UeSaveBlob.Field(pair, "Index"));
            if (index is 9 or 13 && UeSaveBlob.Field(pair, "Value") is { } value)
            {
                UeSaveBlob.SetInt(value, -1);
            }
        }
    }

    private static string ProspectLabel(ItemLoss loss) =>
        string.IsNullOrWhiteSpace(loss.Prospect) ? loss.ProspectKey : loss.Prospect;

    private static IEnumerable<string> ProspectNames(ItemLoss loss)
    {
        if (!string.IsNullOrWhiteSpace(loss.ProspectKey))
        {
            yield return loss.ProspectKey;
        }

        if (!string.IsNullOrWhiteSpace(loss.Prospect))
        {
            yield return loss.Prospect;
        }
    }

    private static bool NamesMatch(string fileName, ItemLoss loss)
    {
        foreach (var prospect in ProspectNames(loss))
        {
            if (fileName.Equals(prospect, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var dash = prospect.IndexOf(" — ", StringComparison.Ordinal);
            if (dash > 0 &&
                fileName.Equals(prospect[..dash].Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? FindLiveProspect(string watch, ItemLoss loss)
    {
        if (!Directory.Exists(watch))
        {
            return null;
        }

        return Directory.EnumerateFiles(watch, "*.json", SearchOption.AllDirectories)
            .Where(path =>
                path.Contains($"{Path.DirectorySeparatorChar}Prospects{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                !path.Contains(BackupService.RestoreSafetyFolderName, StringComparison.OrdinalIgnoreCase) &&
                NamesMatch(Path.GetFileNameWithoutExtension(path), loss))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static string? ReadZipProspect(string zipPath, ItemLoss loss)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var entry = zip.Entries.FirstOrDefault(item =>
            NamesMatch(Path.GetFileNameWithoutExtension(item.Name), loss) &&
            (item.FullName.Contains("Prospects/", StringComparison.OrdinalIgnoreCase) ||
             item.FullName.Contains(@"Prospects\", StringComparison.OrdinalIgnoreCase)));
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string? CopyLiveFile(string watch, string livePath)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var root = Path.Combine(watch, BackupService.RestoreSafetyFolderName, stamp);
        var relative = Path.GetRelativePath(watch, livePath);
        var dest = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.Copy(livePath, dest, overwrite: false);
        return dest;
    }

    private static string Humanize(string name) => name.Replace('_', ' ').Trim();

    private static string Friendly(string className)
    {
        var name = className;
        if (name.StartsWith("BP_", StringComparison.Ordinal))
        {
            name = name[3..];
        }

        if (name.EndsWith("_C", StringComparison.Ordinal))
        {
            name = name[..^2];
        }

        return name.Replace('_', ' ').Trim();
    }
}
