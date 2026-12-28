using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using UnityEngine;

namespace HomeStorage;

/// <summary>
/// Makes the two racks known to the game as things you can craft, carry and put down. They're put together from the
/// game's own sapling, bow and leather while it runs, and so are the dried fish, from the game's raw ones. A save only
/// holds their name and place, so without this mod the game finds no such thing, skips it and loads the rest.
/// </summary>
internal static class RackItems
{
    public const string Hide = "GEAR_HideRack", Meat = "GEAR_MeatRack";

    /// <summary>The fish you catch. The big bass of the stories isn't one of them, it's wanted whole.</summary>
    private static readonly (string kind, string name, string text)[] Fish =
    {
        ("CohoSalmon", "Coho Salmon (Dried)", "Salmon, dried whole on a rack. Keeps for a very long time."),
        ("LakeWhiteFish", "Lake Whitefish (Dried)", "Whitefish, dried whole on a rack. Keeps for a very long time."),
        ("RainbowTrout", "Rainbow Trout (Dried)", "Trout, dried whole on a rack. Keeps for a very long time."),
        ("SmallMouthBass", "Smallmouth Bass (Dried)", "Bass, dried whole on a rack. Keeps for a very long time."),
    };

    private const string RawPrefix = "GEAR_Raw", DriedPrefix = "GEAR_Dried", PicturePrefix = "ico_GearItem__";

    /// <summary>
    /// What a kilogram of dried fish holds. More than fresh fish (250 to 300) and cooked fish (about 450), less than jerky
    /// (3500), as the bones are still in. The game works out a fish's calories from its weight with this when it loads.
    /// </summary>
    public const float DriedCaloriesPerKG = 2000f;

    private static readonly (string key, string text)[] Words =
    {
        ("HOMESTORAGE_HideRack", "Hide Rack"),
        ("HOMESTORAGE_HideRackText", "Lashed poles for curing hides and guts. Holds two hides, or one from a bear or moose, and four guts or rabbit pelts. Needs shelter."),
        ("HOMESTORAGE_MeatRack", "Drying Rack"),
        ("HOMESTORAGE_MeatRackText", "Lashed poles with leather loops for drying raw meat and fish. Holds nine pieces. Needs shelter."),
        ("HOMESTORAGE_HangHides", "Hang Hides"),
        ("HOMESTORAGE_HangGuts", "Hang Guts"),
        ("HOMESTORAGE_HangOne", "Hang One"),
        ("HOMESTORAGE_FillRack", "Fill Rack"),
        ("HOMESTORAGE_HangMeat", "Hang Meat"),
        ("HOMESTORAGE_HangFish", "Hang Fish"),
        ("HOMESTORAGE_TakeDry", "Take Dried"),
        ("HOMESTORAGE_TakeAll", "Take All"),
        ("HOMESTORAGE_PickUp", "Pick Up"),
    };

    private static readonly Dictionary<string, GameObject> made = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Texture2D> pictures = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<BlueprintItem> recipes = new();
    /// <summary>The switch on the Mods page. Off takes the two recipes off the crafting list; standing racks keep working.</summary>
    public static MelonPreferences_Entry<bool>? Offered;
    private static GameObject? shelf;
    private static IntPtr knownWords;
    private static bool broken;
    private static MelonLogger.Instance log = null!;

    public static RackShape HideShape { get; } = RackShape.HidePoles();
    public static RackShape MeatShape { get; } = RackShape.MeatPoles();

    public static bool IsRack(string name) => name is Hide or Meat;

    /// <summary>What a raw fish turns into on the rack, or null if it's no fish that dries.</summary>
    public static string? DriedFrom(string raw)
    {
        foreach ((string kind, _, _) in Fish)
        {
            if (raw.Length == RawPrefix.Length + kind.Length && raw.StartsWith(RawPrefix, StringComparison.Ordinal) && raw.EndsWith(kind, StringComparison.Ordinal))
                return DriedPrefix + kind;
        }
        return null;
    }

    /// <summary>The kind of fish in a name like "GEAR_DriedCohoSalmon", or null.</summary>
    private static string? DriedKind(string name, string prefix)
    {
        if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return null;
        foreach ((string kind, _, _) in Fish)
        {
            if (name.Length == prefix.Length + kind.Length && name.EndsWith(kind, StringComparison.OrdinalIgnoreCase))
                return kind;
        }
        return null;
    }

    public static void Begin(HarmonyLib.Harmony harmony, MelonLogger.Instance logger)
    {
        log = logger;
        void Before(MethodBase? target, string name) => harmony.Patch(Found(target, name), prefix: new HarmonyMethod(typeof(RackItems), name));
        void After(MethodBase? target, string name) => harmony.Patch(Found(target, name), postfix: new HarmonyMethod(typeof(RackItems), name));

        // first of all the one that lets a save with racks in it load them
        Before(AccessTools.Method(typeof(Resources), nameof(Resources.Load), new[] { typeof(string), typeof(Il2CppSystem.Type) }), nameof(FindRack));
        Before(AccessTools.Method(typeof(Utils), nameof(Utils.GetInventoryGridIconTexture)), nameof(FindPicture));
        After(AccessTools.Method(typeof(BlueprintDisplayItem), nameof(BlueprintDisplayItem.Setup)), nameof(ShowPicture));
        Before(AccessTools.Method(typeof(Panel_Crafting), nameof(Panel_Crafting.ApplyFilter)), nameof(AddRecipes));
    }

    private static MethodBase Found(MethodBase? target, string name) =>
        target ?? throw new MissingMethodException($"The game has no place for {name}.");

    /// <summary>The game drops its word list when the language changes, so this looks each time whether the words are there.</summary>
    public static void KeepWords()
    {
        StringTable? table = Localization.s_CurrentLanguageStringTable;
        if (table == null || table.Pointer == knownWords || !table.IsInitialized())
            return;
        knownWords = table.Pointer;
        foreach ((string key, string text) in Words.Concat(Fish.SelectMany(f => new[] { (FishWord(f.kind), f.name), (FishWord(f.kind) + "Text", f.text) })))
        {
            var entry = table.DoesKeyExist(key) ? table.GetEntryFromKey(key) : table.AddEntryForKey(key);
            for (int i = 0; i < entry.m_Languages.Count; i++)
                entry.m_Languages[i] = text;
        }
    }

    private static string FishWord(string kind) => "HOMESTORAGE_Dried" + kind;

    private static bool FindRack(string path, Il2CppSystem.Type systemTypeInstance, ref UnityEngine.Object __result)
    {
        if (path == null)
            return true;
        string? name = path.Equals(Hide, StringComparison.OrdinalIgnoreCase) ? Hide : path.Equals(Meat, StringComparison.OrdinalIgnoreCase) ? Meat
            : DriedKind(path, DriedPrefix) is { } kind ? DriedPrefix + kind : null;
        GameObject? rack = name != null ? Get(name) : null;
        if (rack == null)
            return true;
        string wanted = systemTypeInstance != null ? systemTypeInstance.Name : "";
        __result = wanted == nameof(GearItem) ? rack.GetComponent<GearItem>() : rack;
        return false;
    }

    private static bool FindPicture(string name, ref Texture2D __result)
    {
        if (name == null)
            return true;
        Texture2D? picture = name.EndsWith("Rack", StringComparison.OrdinalIgnoreCase) ? Picture(name.Substring(name.LastIndexOf('_') + 1))
            : DriedKind(name, PicturePrefix + "Dried") is { } kind ? DriedPicture(kind) : null;
        if (picture == null)
            return true;
        __result = picture;
        return false;
    }

    private static void ShowPicture(BlueprintDisplayItem __instance, BlueprintItem bpi)
    {
        GearItem? result = bpi != null ? bpi.m_CraftedResult : null;
        if (result == null || !IsRack(result.name) || __instance.m_Icon == null)
            return;
        Texture2D? picture = Picture(result.name.Substring("GEAR_".Length) + "_craft");
        if (picture != null)
        {
            __instance.m_Icon.mainTexture = picture;
            __instance.m_Icon.enabled = true;
        }
    }

    private static void AddRecipes(Panel_Crafting __instance)
    {
        if (broken || __instance.m_BlueprintItems == null)
            return;
        try
        {
            if (recipes.Count == 0)
            {
                recipes.Add(Recipe(Hide, 480, ("GEAR_Stick", 14), ("GEAR_ReclaimedWoodB", 2), ("GEAR_LeatherDried", 2)));
                recipes.Add(Recipe(Meat, 360, ("GEAR_Stick", 12), ("GEAR_ReclaimedWoodB", 1), ("GEAR_LeatherDried", 2)));
            }
            var list = __instance.m_BlueprintItems;
            bool offered = Offered is not { Value: false };
            foreach (BlueprintItem recipe in recipes)
            {
                int at = -1;
                for (int i = list.Count - 1; i >= 0 && at < 0; i--)
                    if (list[i] != null && list[i].Pointer == recipe.Pointer)
                        at = i;
                if (at < 0 && offered)
                    list.Add(recipe);
                else if (at >= 0 && !offered)
                    list.RemoveAt(at);
            }
        }
        catch (Exception ex)
        {
            broken = true;
            log.Error($"The racks can't be crafted until the next launch after an unexpected problem: {ex}");
        }
    }

    private static BlueprintItem Recipe(string result, int minutes, params (string name, int count)[] needs)
    {
        GameObject holder = new("BLUEPRINT_" + result);
        holder.transform.SetParent(Shelf(), false);
        BlueprintItem recipe = holder.AddComponent<BlueprintItem>();
        recipe.m_RequiredGear = new Il2CppReferenceArray<GearItem>(needs.Select(n => Gear(n.name)).ToArray());
        recipe.m_RequiredGearUnits = new Il2CppStructArray<int>(needs.Select(n => n.count).ToArray());
        // any cutting tool, as for the game's own bow
        recipe.m_RequiredTool = Gear("GEAR_Knife").GetComponent<ToolsItem>();
        recipe.m_OptionalTools = new Il2CppReferenceArray<ToolsItem>(
            new[] { "GEAR_Hatchet", "GEAR_HatchetImprovised", "GEAR_KnifeImprovised", "GEAR_KnifeScrapMetal", "GEAR_JeremiahKnife" }
                .Select(n => Resources.Load<GameObject>(n)).Where(g => g != null).Select(g => g.GetComponent<ToolsItem>()).Where(t => t != null).ToArray());
        recipe.m_CraftedResult = (Get(result) ?? throw new InvalidOperationException($"{result} could not be made.")).GetComponent<GearItem>();
        recipe.m_CraftedResultCount = 1;
        recipe.m_DurationMinutes = minutes;
        recipe.m_CraftingAudio = "Play_CraftingWood";
        recipe.m_RequiresLight = true;
        recipe.m_Locked = false;
        recipe.m_AppliedSkill = SkillType.None;
        recipe.m_ImprovedSkill = SkillType.None;
        recipe.m_RequiredCraftingLocation = CraftingLocation.Anywhere;
        recipe.m_CanIncreaseRepairSkill = false;
        return recipe;
    }

    private static GearItem Gear(string name)
    {
        GameObject? found = Resources.Load<GameObject>(name);
        GearItem? gear = found != null ? found.GetComponent<GearItem>() : null;
        return gear != null ? gear : throw new InvalidOperationException($"The game has no {name}.");
    }

    /// <summary>The rack that every rack in the world is a copy of.</summary>
    private static GameObject? Get(string name)
    {
        if (made.TryGetValue(name, out GameObject? known) && known != null)
            return known;
        try
        {
            return made[name] = DriedKind(name, DriedPrefix) is { } kind ? MakeFish(name, kind) : Make(name);
        }
        catch (Exception ex)
        {
            log.Error($"{name} could not be made: {ex}");
            // a dried fish in a save must not get lost, so it loads as a cooked one that time
            return DriedKind(name, DriedPrefix) is { } kind ? Resources.Load<GameObject>("GEAR_Cooked" + kind) : null;
        }
    }

    /// <summary>A switched-off place outside every scene. Things in it exist but never start.</summary>
    private static Transform Shelf()
    {
        if (shelf == null)
        {
            shelf = new GameObject("HomeStorageRacks");
            shelf.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(shelf);
        }
        return shelf.transform;
    }

    private static GameObject Make(string name)
    {
        bool meat = name == Meat;
        RackShape shape = meat ? MeatShape : HideShape;
        GameObject pattern = Gear("GEAR_MapleSaplingDried").gameObject;
        // the bow's bark, wood and cut ends, and the game's cured leather for the straps
        Material wood = Gear("GEAR_Bow").GetComponentInChildren<MeshRenderer>(true).sharedMaterials[0];
        Material leather = Gear("GEAR_LeatherDried").GetComponentInChildren<MeshRenderer>(true).sharedMaterial;

        GameObject rack = UnityEngine.Object.Instantiate(pattern, Shelf());
        rack.name = name;
        rack.transform.localPosition = Vector3.zero;
        rack.transform.localRotation = Quaternion.identity;
        rack.transform.localScale = Vector3.one;
        for (int i = rack.transform.childCount - 1; i >= 0; i--)
            UnityEngine.Object.DestroyImmediate(rack.transform.GetChild(i).gameObject);
        Remove<StackableItem>(rack);
        Remove<LODGroup>(rack);

        MeshRenderer poles = Part(rack, "Poles", shape.Wood, wood), ties = Part(rack, "Ties", shape.Ties, leather);
        BoxCollider box = rack.GetComponent<BoxCollider>();
        box.center = new Vector3(0f, meat ? 0.78f : 0.84f, 0f);
        box.size = new Vector3(meat ? 1.4f : 2.05f, meat ? 1.46f : 1.6f, 0.5f);
        Rigidbody? body = rack.GetComponent<Rigidbody>();
        if (body != null)
            body.isKinematic = true;

        GearItem gear = rack.GetComponent<GearItem>();
        gear.m_StackableItem = null;
        gear.m_MeshRenderers = new Il2CppReferenceArray<MeshRenderer>(new[] { poles, ties });
        gear.m_LocalizedDisplayName = new LocalizedString { m_LocalizationID = meat ? "HOMESTORAGE_MeatRack" : "HOMESTORAGE_HideRack" };
        gear.m_LocalizedDescription = new LocalizedString { m_LocalizationID = meat ? "HOMESTORAGE_MeatRackText" : "HOMESTORAGE_HideRackText" };
        gear.m_Type = GearTypeEnum.Tool;
        gear.m_WeightKG = meat ? 3f : 4f;
        gear.m_MaxHP = gear.m_CurrentHP = 100f;
        gear.m_DailyHPDecay = 0f;
        gear.m_StartCondition = GearStartCondition.Perfect;
        gear.m_SpawnChance = 100f;

        Inspect? inspect = rack.GetComponent<Inspect>();
        if (inspect != null)
        {
            inspect.m_DistanceFromCamera = 1.2f;
            inspect.m_Offset = new Vector3(0f, -0.28f, 0f);
            inspect.m_Angles = new Vector3(0f, 205f, 0f);
            inspect.m_RndAngles = Vector3.zero;
            inspect.m_Scale = new Vector3(0.36f, 0.36f, 0.36f);
        }
        return rack;
    }

    /// <summary>The raw fish, brown and shrunk, and as lasting and safe to eat as the game's jerky.</summary>
    private static GameObject MakeFish(string name, string kind)
    {
        GearItem jerky = Gear(Racks.Jerky);
        GameObject fish = UnityEngine.Object.Instantiate(Gear(RawPrefix + kind).gameObject, Shelf());
        fish.name = name;
        fish.transform.localPosition = Vector3.zero;
        fish.transform.localRotation = Quaternion.identity;
        // it can't be cooked, so away with that and the shapes it has in a pan
        Remove<MeshSwapItem>(fish);
        Remove<Cookable>(fish);
        Remove<Scent>(fish);
        for (int i = fish.transform.childCount - 1; i >= 0; i--)
        {
            GameObject part = fish.transform.GetChild(i).gameObject;
            if (!part.name.StartsWith("OBJ_Raw", StringComparison.Ordinal))
                UnityEngine.Object.DestroyImmediate(part);
        }

        MeshRenderer skin = fish.GetComponentInChildren<MeshRenderer>(true);
        skin.sharedMaterial = new Material(skin.sharedMaterial) { name = "HomeStorage " + name, hideFlags = HideFlags.HideAndDontSave, color = Racks.DryFish };
        skin.transform.localScale = Vector3.Scale(skin.transform.localScale, Racks.DryFishSize);

        GearItem gear = fish.GetComponent<GearItem>();
        gear.m_Cookable = null;
        gear.m_Scent = null;
        gear.m_ScentIntensity = jerky.m_ScentIntensity;
        gear.m_MeshRenderers = new Il2CppReferenceArray<MeshRenderer>(new[] { skin });
        gear.m_LocalizedDisplayName = new LocalizedString { m_LocalizationID = FishWord(kind) };
        gear.m_LocalizedDescription = new LocalizedString { m_LocalizationID = FishWord(kind) + "Text" };
        gear.m_MaxHP = gear.m_CurrentHP = jerky.m_MaxHP;
        gear.m_DailyHPDecay = jerky.m_DailyHPDecay;

        FoodItem food = fish.GetComponent<FoodItem>(), like = jerky.GetComponent<FoodItem>();
        food.m_IsRawMeat = false;
        food.m_DailyHPDecayInside = like.m_DailyHPDecayInside;
        food.m_DailyHPDecayOutside = like.m_DailyHPDecayOutside;
        food.m_ChanceFoodPoisoning = like.m_ChanceFoodPoisoning;
        food.m_ChanceFoodPoisoningLowCondition = like.m_ChanceFoodPoisoningLowCondition;
        food.m_ChanceFoodPoisoningRuined = like.m_ChanceFoodPoisoningRuined;

        // the same calories as three quarters of a raw one, for the rare case that the game makes one by itself
        FoodWeight weight = fish.GetComponent<FoodWeight>();
        float lighter = weight.m_CaloriesPerKG * Racks.FoodKept / DriedCaloriesPerKG;
        weight.m_MinWeightKG *= lighter;
        weight.m_MaxWeightKG *= lighter;
        weight.m_CaloriesPerKG = DriedCaloriesPerKG;
        gear.m_WeightKG = weight.m_MinWeightKG;
        food.m_CaloriesTotal = food.m_CaloriesRemaining = gear.m_WeightKG * DriedCaloriesPerKG;
        return fish;
    }

    private static void Remove<T>(GameObject from) where T : Component
    {
        T? part = from.GetComponent<T>();
        if (part != null)
            UnityEngine.Object.DestroyImmediate(part);
    }

    private static MeshRenderer Part(GameObject rack, string name, RackPart part, Material material)
    {
        GameObject holder = new(name) { layer = rack.layer };
        holder.transform.SetParent(rack.transform, false);
        holder.AddComponent<MeshFilter>().sharedMesh = ToMesh("HomeStorage" + rack.name + name, part.Points, part.Normals, part.Uv, part.Triangles);
        MeshRenderer renderer = holder.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        return renderer;
    }

    public static Mesh ToMesh(string name, List<System.Numerics.Vector3> points, List<System.Numerics.Vector3>? normals, List<System.Numerics.Vector2> uv, List<int> triangles)
    {
        Mesh mesh = new() { name = name, hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = new Il2CppStructArray<Vector3>(points.Select(p => new Vector3(p.X, p.Y, p.Z)).ToArray());
        mesh.uv = new Il2CppStructArray<Vector2>(uv.Select(p => new Vector2(p.X, p.Y)).ToArray());
        mesh.triangles = new Il2CppStructArray<int>(triangles.ToArray());
        if (normals != null)
            mesh.normals = new Il2CppStructArray<Vector3>(normals.Select(p => new Vector3(p.X, p.Y, p.Z)).ToArray());
        else
            mesh.RecalculateNormals();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Texture2D? Picture(string name)
    {
        if (pictures.TryGetValue(name, out Texture2D? known) && known != null)
            return known;
        using Stream? file = Assembly.GetExecutingAssembly().GetManifestResourceStream(name + ".png");
        if (file == null)
            return null;
        using MemoryStream bytes = new();
        file.CopyTo(bytes);
        Texture2D picture = new(2, 2, TextureFormat.RGBA32, true) { name = "HomeStorage " + name, hideFlags = HideFlags.HideAndDontSave };
        if (!ImageConversion.LoadImage(picture, bytes.ToArray(), true))
            return null;
        picture.wrapMode = TextureWrapMode.Clamp;
        return pictures[name] = picture;
    }

    /// <summary>The game's own picture of the raw fish, browned the way the fish itself is.</summary>
    private static Texture2D? DriedPicture(string kind)
    {
        if (pictures.TryGetValue(kind, out Texture2D? known) && known != null)
            return known;
        Texture2D? raw = Utils.GetInventoryGridIconTexture(PicturePrefix + "Raw" + kind);
        if (raw == null)
            return null;

        // the game's pictures can't be read as they are, only drawn, so draw it and read that
        RenderTexture before = RenderTexture.active, canvas = RenderTexture.GetTemporary(raw.width, raw.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        Texture2D picture = new(raw.width, raw.height, TextureFormat.RGBA32, true) { name = "HomeStorage Dried" + kind, hideFlags = HideFlags.HideAndDontSave };
        try
        {
            Graphics.Blit(raw, canvas);
            RenderTexture.active = canvas;
            picture.ReadPixels(new Rect(0f, 0f, raw.width, raw.height), 0, 0, false);
        }
        finally
        {
            RenderTexture.active = before;
            RenderTexture.ReleaseTemporary(canvas);
        }
        Color32[] points = picture.GetPixels32();
        for (int i = 0; i < points.Length; i++)
            points[i] = Browned(points[i]);
        picture.SetPixels32(new Il2CppStructArray<Color32>(points));
        picture.wrapMode = TextureWrapMode.Clamp;
        picture.Apply(true, true);
        return pictures[kind] = picture;
    }

    private static Color32 Browned(Color32 from)
    {
        float grey = from.r * 0.3f + from.g * 0.59f + from.b * 0.11f;
        byte Mix(byte part, float brown) => (byte)Math.Clamp((part * 0.35f + grey * 0.65f) * brown, 0f, 255f);
        return new Color32(Mix(from.r, 0.80f), Mix(from.g, 0.62f), Mix(from.b, 0.46f), from.a);
    }
}
