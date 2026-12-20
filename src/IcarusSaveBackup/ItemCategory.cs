using System.Reflection;
using System.Text.Json;

namespace IcarusSaveBackup;

public static class ItemCategory
{
    public const string Tool = "Tool";
    public const string Weapon = "Weapon";
    public const string Alteration = "Alteration";
    public const string Attachment = "Attachment";
    public const string Ammo = "Ammo";
    public const string Food = "Food";
    public const string Drink = "Drink";
    public const string Medical = "Medical";
    public const string Ore = "Ore";
    public const string Resource = "Resource";
    public const string Armor = "Armor";
    public const string Building = "Building";
    public const string Deployable = "Deployable";
    public const string Seed = "Seed";
    public const string Fish = "Fish";
    public const string Animal = "Animal";
    public const string Pouch = "Pouch";
    public const string Other = "Other";

    public static readonly string[] All =
    [
        Tool, Weapon, Alteration, Attachment, Ammo,
        Food, Drink, Medical, Ore, Resource, Armor,
        Building, Deployable, Seed, Fish, Animal, Pouch, Other
    ];

    public static readonly string[] DefaultLossCategories = [Tool, Weapon];

    private static readonly Dictionary<string, string> Official = LoadOfficial();

    private static readonly string[] ToolTokens =
    [
        "Pickaxe", "Sickle", "Sledgehammer", "Knife", "Machete", "Axe",
        "Hammer", "Scythe", "Shovel", "Lantern", "Flare", "SplineTool",
        "Fishing_Rod", "RepairTool", "Flashlight", "Binoculars", "FireWhacker",
        "FireExtinguisher", "Torch"
    ];

    private static readonly string[] WeaponTokens =
    [
        "Spear", "Crossbow", "Longbow", "Recurve", "Bow", "Rifle", "Shotgun",
        "Pistol", "Sword", "Grenade", "Molotov"
    ];

    private static readonly string[] AttachmentTokens =
    [
        "Attachment", "Sight", "Scope", "Grip", "Barrel",
        "Magazine", "Stock", "Muzzle", "Suppressor", "Compensator", "Bipod"
    ];

    private static readonly string[] AlterationTokens =
    [
        "Alteration", "Module"
    ];

    private static readonly string[] AmmoTokens =
    [
        "Arrow", "Ammo", "Shell", "Bolt"
    ];

    private static readonly string[] FoodTokens =
    [
        "Food_", "Raw_", "Cooked_", "Dried_", "Spoiled_", "Berry", "Meat", "Steak",
        "Bacon", "Tbone", "Bread", "Soup", "Pie", "Stew", "Salad", "Ration",
        "Dough", "Pastry", "Jam", "Corn", "Carrot", "Tomato", "Potato", "Pumpkin",
        "Mushroom", "Squash", "Watermelon", "Bean", "Soy", "Coconut", "Pumpkin",
        "Fillet", "Chunks", "Muffin", "Roll", "Fruit", "Vegetable", "Avocado",
        "Strawberry", "Rhubarb", "Kumara", "Pumpkin", "Dish"
    ];

    private static readonly string[] DrinkTokens =
    [
        "Waterskin", "Canteen", "Thermos", "Soda", "Water_Bottle", "Juice"
    ];

    private static readonly string[] MedicalTokens =
    [
        "Bandage", "Paste_", "Pill", "Vaccine", "Splint", "Antibiotic", "Antiparasitic",
        "Antipoison", "Suture", "Tonic", "Gel", "Health_", "Stamina_"
    ];

    private static readonly string[] OreTokens =
    [
        "Oxite", "Sulfur", "Coal", "Silica", "Ore", "Gold", "Iron", "Copper",
        "Aluminium", "Titanium", "Platinum", "Stone", "Salt", "Clay", "Sodium",
        "Exotics", "Iron_Ingot", "Copper_Ingot", "Steel_Ingot"
    ];

    private static readonly string[] ResourceTokens =
    [
        "Wood", "Stick", "Fiber", "Fibre", "Leather", "Fur", "Bone", "Resin",
        "Charcoal", "Rope", "Nail", "Glass", "Ice", "Honey", "Wax", "Oil",
        "Plant", "Bark", "Thatch"
    ];

    private static readonly string[] ArmorTokens =
    [
        "Armour", "Armor", "Helmet", "Chest", "Gloves", "Boots", "Head_",
        "Body_", "Legs_", "Feet_", "Arms_"
    ];

    private static readonly string[] BuildingTokens =
    [
        "Floor", "Wall", "Ramp", "Roof", "Beam", "Door", "Window", "Foundation",
        "Railing", "Stairs", "Ceiling", "Pillar", "Hatch"
    ];

    private static readonly string[] DeployableTokens =
    [
        "Bench", "Campfire", "Chest", "Bed", "Furnace", "Anvil", "Fireplace",
        "Extractor", "Crop_Plot", "Compost", "Crate", "Storage", "Table",
        "Chair", "Spotlight", "Beacon"
    ];

    private static readonly string[] SeedTokens = ["Seed"];

    private static readonly string[] FishTokens = ["Fish_"];

    private static readonly string[] AnimalTokens =
    [
        "AnimalCarcass", "Carcass", "Trophy", "Pelt", "Hide"
    ];

    public static string Of(string name, string resolvedKind)
    {
        name ??= "";
        resolvedKind ??= "";

        var row = ItemKinds.ToRowName(name);
        if (Official.TryGetValue(row, out var official) && !string.IsNullOrWhiteSpace(official))
        {
            return official;
        }

        if (name.Contains("Pouch", StringComparison.OrdinalIgnoreCase))
        {
            return Pouch;
        }

        if (ContainsAny(name, AmmoTokens) ||
            resolvedKind is "Disposable" && ContainsAny(name, AmmoTokens))
        {
            return Ammo;
        }

        if (ContainsAny(name, AttachmentTokens))
        {
            return Attachment;
        }

        if (resolvedKind is "Upgrade" || ContainsAny(name, AlterationTokens))
        {
            return Alteration;
        }

        if (resolvedKind is "Weapon" || ContainsAny(name, WeaponTokens))
        {
            return Weapon;
        }

        if (resolvedKind is "Tool" || ContainsAny(name, ToolTokens))
        {
            return Tool;
        }

        if (ContainsAny(name, SeedTokens))
        {
            return Seed;
        }

        if (ContainsAny(name, AnimalTokens))
        {
            return Animal;
        }

        if (ContainsAny(name, FishTokens) && !ContainsAny(name, FoodTokens))
        {
            return Fish;
        }

        if (ContainsAny(name, DrinkTokens))
        {
            return Drink;
        }

        if (ContainsAny(name, MedicalTokens))
        {
            return Medical;
        }

        if (ContainsAny(name, FoodTokens))
        {
            return Food;
        }

        if (ContainsAny(name, ArmorTokens))
        {
            return Armor;
        }

        if (resolvedKind is "Deployable" || ContainsAny(name, DeployableTokens))
        {
            return Deployable;
        }

        if (ContainsAny(name, BuildingTokens))
        {
            return Building;
        }

        if (ContainsAny(name, OreTokens))
        {
            return Ore;
        }

        if (ContainsAny(name, ResourceTokens))
        {
            return Resource;
        }

        return Other;
    }

    public static string FilterGroup(string category) =>
        string.IsNullOrWhiteSpace(category) ? Other : category;

    public static string FilterLabel(string category) => category switch
    {
        Tool => "Tools",
        Weapon => "Weapons",
        Alteration => "Alterations",
        Attachment => "Attachments",
        Ammo => "Ammo",
        Food => "Food",
        Drink => "Drink",
        Medical => "Medical",
        Ore => "Ore",
        Resource => "Resources",
        Armor => "Armor",
        Building => "Building",
        Deployable => "Deployables",
        Seed => "Seeds",
        Fish => "Fish",
        Animal => "Animals",
        Pouch => "Pouches",
        Other => "Other",
        _ => category
    };

    private static Dictionary<string, string> LoadOfficial()
    {
        try
        {
            var assembly = Assembly.GetExecutingAssembly();
            var resource = assembly.GetManifestResourceNames()
                .FirstOrDefault(item => item.EndsWith("ItemCategories.json", StringComparison.OrdinalIgnoreCase));
            if (resource is null)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            using var stream = assembly.GetManifestResourceStream(resource);
            if (stream is null)
            {
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            return loaded is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Could not load item categories: {ex.Message}");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static bool ContainsAny(string name, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (name.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
