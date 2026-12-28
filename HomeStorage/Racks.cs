using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using Num = System.Numerics;

namespace HomeStorage;

/// <summary>
/// Hangs hides, guts, meat and fish on the racks. What hangs is the thing itself, put down in the world at its place on the
/// rack, so the game saves it like anything else you put down. Nothing is remembered here: after loading, whatever
/// lies exactly at a place on a rack is hanging there.
/// </summary>
internal sealed class Racks
{
    public const string Jerky = "GEAR_BeefJerky";
    /// <summary>The switch on the Mods page for the "ready" line.</summary>
    public static MelonPreferences_Entry<bool>? Note;
    public const float FoodKept = 0.75f; // how much of the food is left after drying
    private const float MeatDays = 3f;
    /// <summary>What one piece of rack jerky holds. The game's own jerky holds 350.</summary>
    private const float JerkyCalories = 450f;

    /// <summary>Dry fish: brown, thinner from side to side and a bit from belly to back.</summary>
    public static readonly Color DryFish = new(0.64f, 0.51f, 0.38f);
    public static readonly Vector3 DryFishSize = new(0.88f, 0.6f, 1f);
    private static readonly Color DryMeat = new(0.5f, 0.36f, 0.3f);
    private const float TailInLoop = 0.05f; // a fish hangs by the thin part above the tail fin

    private enum Kind { None, Hide, Small, Meat, Fish }

    private sealed class Hung
    {
        public GearItem Item = null!;
        public Kind Kind;
        public int Slot;
        public bool Wide;
        public MeshFilter? Filter;
        public Mesh? Flat;
        public MeshRenderer? Renderer;
        public int Shade = -1;
        public Vector3 Size;
    }

    private sealed class Rack
    {
        public GearItem Item = null!;
        public bool ForMeat;
        public readonly List<Hung> Things = new();
        public RackShape Shape => ForMeat ? RackItems.MeatShape : RackItems.HideShape;
    }

    private static Racks? current;
    private const string BentPrefix = "HomeStorage ";
    private static readonly Dictionary<string, (Mesh flat, Mesh bent)> draped = new(); // by the place on the rack and the name of the flat one

    private readonly MelonLogger.Instance log;
    private readonly Dictionary<IntPtr, Rack> racks = new();
    private readonly List<Il2CppSystem.Action> choices = new(); // kept here, or they're cleaned up before you choose
    private Action? chosen;
    private readonly HashSet<string> told = new(); // what's ready and has had its note, for as long as the game runs
    private float nextLook, playingSince = -1f;
    private bool stopped, quiet;

    public Racks(HarmonyLib.Harmony harmony, MelonLogger.Instance log)
    {
        this.log = log;
        RackItems.Begin(harmony, log);
        void Before(MethodBase? target, string name) => harmony.Patch(target ?? throw new MissingMethodException(name), prefix: new HarmonyMethod(typeof(Racks), name));

        Before(AccessTools.Method(typeof(PlayerManager), nameof(PlayerManager.ProcessInspectablePickupItem)), nameof(OnUse));
        Before(AccessTools.Method(typeof(PlayerManager), nameof(PlayerManager.StartPlaceMesh), new[] { typeof(GameObject), typeof(float), typeof(PlaceMeshFlags) }), nameof(OnMove));
        Before(AccessTools.Method(typeof(GearItem), nameof(GearItem.Deserialize)), nameof(OnLoad));
        Before(AccessTools.Method(typeof(EvolveItem), nameof(EvolveItem.DoEvolution)), nameof(OnDone));
        harmony.Patch(AccessTools.Method(typeof(GearItem), nameof(GearItem.GetHoverText)), postfix: new HarmonyMethod(typeof(Racks), nameof(OnHover)));
        current = this;
    }

    public void Forget()
    {
        racks.Clear();
        choices.Clear();
        chosen = null;
        nextLook = 0f;
        playingSince = -1f;
    }

    public void Update()
    {
        if (stopped)
            return;
        try
        {
            if (chosen != null)
            {
                Action now = chosen;
                chosen = null;
                now();
                nextLook = 0f;
            }
            if (Time.unscaledTime >= nextLook)
            {
                nextLook = Time.unscaledTime + 1f;
                Look();
                try
                {
                    if (!quiet && Note is not { Value: false })
                        TellWhatsReady();
                }
                catch (Exception ex)
                {
                    quiet = true; // the racks themselves go on
                    log.Warning($"No more notes about the racks until the next launch: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            stopped = true;
            log.Error($"The racks stopped until the next launch after an unexpected problem: {ex}");
        }
    }

    // ---- what hangs where

    private static Kind KindOf(string name) => name switch
    {
        "GEAR_LeatherHide" or "GEAR_LeatherHideDried" or "GEAR_WolfPelt" or "GEAR_WolfPeltDried" or "GEAR_BearHide" or "GEAR_BearHideDried"
            or "GEAR_MooseHide" or "GEAR_MooseHideDried" => Kind.Hide,
        "GEAR_RabbitPelt" or "GEAR_RabbitPeltDried" or "GEAR_Gut" or "GEAR_GutDried" => Kind.Small,
        _ => IsRawMeat(name) ? Kind.Meat : RackItems.DriedFrom(name) != null ? Kind.Fish : Kind.None,
    };

    /// <summary>Whether a thing from the storage could go on a rack.</summary>
    public static bool CanHang(GearItem item) => NameOf(item) is var name && KindOf(name) is var kind && kind != Kind.None
        && item.m_InProgressCraftItem == null && (IsFood(kind) || !name.EndsWith("Dried", StringComparison.Ordinal));

    private static bool IsFood(Kind kind) => kind is Kind.Meat or Kind.Fish;

    private static bool IsRawMeat(string name) => name.StartsWith("GEAR_RawMeat", StringComparison.Ordinal);

    private static bool IsWide(string name) => name.StartsWith("GEAR_BearHide", StringComparison.Ordinal) || name.StartsWith("GEAR_MooseHide", StringComparison.Ordinal);

    /// <summary>The copies the game makes are called "GEAR_Gut(Clone)" or "GEAR_Gut (1)" at times.</summary>
    private static string NameOf(GearItem item) => Bare(item.name ?? "");

    public static string Bare(string name)
    {
        int end = name.IndexOfAny(new[] { '(', ' ' });
        return end > 0 ? name.Substring(0, end) : name;
    }

    private static bool LiesInWorld(GearItem? item) =>
        item != null && !item.m_InPlayerInventory && !item.m_InsideContainer && item.gameObject.activeInHierarchy;

    private void Look()
    {
        var all = GearManager.m_Gear;
        if (all == null)
            return;
        HashSet<IntPtr> seen = new();
        List<(GearItem item, Kind kind, string name)> loose = new();
        for (int i = 0; i < all.Count; i++)
        {
            GearItem item = all[i];
            if (item == null || !item.m_BeenInPlayerInventory || !LiesInWorld(item))
                continue; // racks and what hangs on them have always been yours first
            string name = NameOf(item);
            if (RackItems.IsRack(name) && item.m_InProgressCraftItem == null)
            {
                seen.Add(item.Pointer);
                if (!racks.ContainsKey(item.Pointer))
                    racks[item.Pointer] = new Rack { Item = item, ForMeat = name == RackItems.Meat };
            }
            else if (KindOf(name) is var kind && kind != Kind.None)
            {
                seen.Add(item.Pointer);
                loose.Add((item, kind, name));
            }
        }

        foreach (IntPtr gone in racks.Keys.Where(k => !seen.Contains(k)).ToList())
            racks.Remove(gone);
        foreach (Rack rack in racks.Values)
            rack.Things.RemoveAll(h => h.Item == null || !seen.Contains(h.Item.Pointer));
        if (racks.Count == 0)
            return;

        HashSet<IntPtr> hanging = racks.Values.SelectMany(r => r.Things).Select(h => h.Item.Pointer).ToHashSet();
        foreach ((GearItem item, Kind kind, string name) in loose)
        {
            if (hanging.Contains(item.Pointer))
                continue;
            foreach (Rack rack in racks.Values)
            {
                int slot = SlotAt(rack, item.transform.position, kind, IsWide(name));
                if (slot < 0)
                    continue;
                Attach(rack, item, kind, name, slot);
                break;
            }
        }
        foreach (Hung thing in racks.Values.SelectMany(r => r.Things).Where(h => IsFood(h.Kind)))
            Darken(thing);
    }

    /// <summary>
    /// One short line when something has finished since the last one, whether you were there or come back to it.
    /// Nothing is saved for this, so after a restart of the game you hear once more about what still hangs there.
    /// </summary>
    private void TellWhatsReady()
    {
        if (playingSince < 0f)
            playingSince = Time.unscaledTime;
        if (Time.unscaledTime - playingSince < 4f || InterfaceManager.IsOverlayActiveCached() || CameraFade.IsFadingIn() || CameraFade.IsFadingOut())
            return; // once the place is all there and you can see the line
        string scene = (GameManager.m_ActiveScene ?? "") + "|";
        Dictionary<string, Hung> dry = new();
        foreach (Rack rack in racks.Values)
        {
            Vector3 at = rack.Item.transform.position;
            foreach (Hung thing in rack.Things.Where(h => h.Item != null && IsDry(h) && !h.Item.IsWornOut()))
                dry[FormattableString.Invariant($"{scene}{at.x:0.0}|{at.y:0.0}|{at.z:0.0}|{thing.Slot}|{NameOf(thing.Item)}")] = thing;
        }
        told.RemoveWhere(k => k.StartsWith(scene, StringComparison.Ordinal) && !dry.ContainsKey(k)); // taken down: the next batch counts again
        List<Hung> fresh = dry.Where(d => !told.Contains(d.Key)).Select(d => d.Value).ToList();
        if (fresh.Count == 0)
            return;
        told.UnionWith(dry.Keys);
        bool Small(Hung h, bool gut) => h.Kind == Kind.Small && NameOf(h.Item).StartsWith("GEAR_Gut", StringComparison.Ordinal) == gut;
        string? line = Notes.Ready(fresh.Count(h => h.Kind == Kind.Meat), fresh.Count(h => h.Kind == Kind.Fish), fresh.Count(h => h.Kind == Kind.Hide),
            fresh.Count(h => Small(h, true)), fresh.Count(h => Small(h, false)));
        if (line == null)
            return;
        HUDMessage.AddMessage(line, 5f, false, false);
        log.Msg($"Told: {line}.");
    }

    private static IEnumerable<int> SlotsFor(Rack rack, Kind kind, bool wide)
    {
        if (rack.ForMeat != IsFood(kind))
            yield break;
        for (int i = 0; i < rack.Shape.Slots.Count; i++)
        {
            if (rack.ForMeat || rack.Shape.Slots[i].Low == (kind == Kind.Small))
            {
                yield return i;
                if (wide)
                    yield break; // it takes both places on top and counts from the first
            }
        }
    }

    private static bool IsFree(Rack rack, int slot, bool wide) =>
        !rack.Things.Any(h => h.Slot == slot || ((wide || h.Wide) && h.Kind == Kind.Hide && slot <= 1));

    private static Vector3 Place(Rack rack, int slot, bool wide)
    {
        Num.Vector3 at = rack.Shape.Slots[slot].At;
        return rack.Item.transform.TransformPoint(new Vector3(wide ? 0f : at.X, at.Y, at.Z));
    }

    private static int SlotAt(Rack rack, Vector3 where, Kind kind, bool wide)
    {
        Vector3 up = rack.Item.transform.up;
        foreach (int slot in SlotsFor(rack, kind, wide))
        {
            if (!IsFree(rack, slot, wide))
                continue;
            Vector3 off = where - Place(rack, slot, wide);
            float above = Vector3.Dot(off, up);
            // hides are held at the pole itself, meat and fish at their middle, somewhere below the loop
            bool fits = IsFood(kind) ? above is > -0.5f and < 0.05f : Mathf.Abs(above) < 0.04f;
            if (fits && (off - up * above).magnitude < (IsFood(kind) ? 0.1f : 0.06f))
                return slot;
        }
        return -1;
    }

    // ---- hanging up and taking down

    private void Attach(Rack rack, GearItem item, Kind kind, string name, int slot)
    {
        Hung thing = new() { Item = item, Kind = kind, Slot = slot, Wide = IsWide(name) };
        rack.Things.Add(thing);
        Rigidbody? body = item.GetComponent<Rigidbody>();
        if (body != null)
            Utils.SetIsKinematic(body, true);
        item.ToggleColliders(false); // you use the rack, not each thing on it
        FindMesh(thing);
        if (IsFood(kind))
        {
            StartDrying(item);
            HangDown(rack, thing);
        }
        else
        {
            item.transform.SetPositionAndRotation(Place(rack, slot, thing.Wide), rack.Item.transform.rotation);
            DrapeOver(rack, thing);
        }
    }

    private static void FindMesh(Hung thing)
    {
        foreach (MeshFilter filter in thing.Item.GetComponentsInChildren<MeshFilter>(false))
        {
            MeshRenderer? renderer = filter.GetComponent<MeshRenderer>();
            if (renderer == null || !renderer.enabled || filter.sharedMesh == null)
                continue;
            thing.Filter = filter;
            thing.Flat = filter.sharedMesh;
            if (thing.Flat.name.StartsWith(BentPrefix, StringComparison.Ordinal) && draped.TryGetValue(thing.Flat.name.Substring(BentPrefix.Length), out var known))
                thing.Flat = known.flat; // it's already laid over a pole
            thing.Renderer = renderer;
            // from the game's own copy, as this one may have shrunk already
            thing.Size = thing.Kind == Kind.Fish ? Resources.Load<GameObject>(NameOf(thing.Item)).GetComponentInChildren<MeshFilter>(true).transform.localScale : Vector3.one;
            return;
        }
    }

    /// <summary>The far end of the meat goes down, and the near end sits in the loop. For a fish the near end is the tail.</summary>
    private static void HangDown(Rack rack, Hung thing)
    {
        Transform at = thing.Item.transform;
        float turn = thing.Slot * 137 % 70 - 35;
        at.rotation = rack.Item.transform.rotation * Quaternion.AngleAxis(turn, Vector3.up) * Quaternion.Euler(90f, 0f, 0f);
        Vector3 end = Vector3.zero;
        if (thing.Filter != null && thing.Flat != null)
        {
            Bounds size = thing.Flat.bounds;
            end = thing.Filter.transform.TransformPoint(new Vector3(size.center.x, size.center.y, size.min.z)) - at.position;
        }
        at.position = Place(rack, thing.Slot, false) - end + rack.Item.transform.up * (thing.Kind == Kind.Fish ? TailInLoop : 0f);
    }

    /// <summary>Lays the game's flat hide over the pole. The bent copy is shared by all hides of that kind at that place.</summary>
    private static void DrapeOver(Rack rack, Hung thing)
    {
        if (thing.Filter == null || thing.Flat == null || !thing.Flat.isReadable)
            return;
        string name = $"{thing.Slot} {thing.Flat.name}"; // each place has its own bend in the pole
        if (!draped.TryGetValue(name, out (Mesh flat, Mesh bent) shape) || shape.flat == null || shape.bent == null)
        {
            Transform item = thing.Item.transform, part = thing.Filter.transform;
            float size = item.lossyScale.x;
            Vector3[] flat = thing.Flat.vertices;
            List<Num.Vector3> points = flat.Select(p => item.InverseTransformPoint(part.TransformPoint(p)) * size).Select(p => new Num.Vector3(p.x, p.y, p.z)).ToList();
            Vector2[] picture = thing.Flat.uv;
            List<Num.Vector2> uv = picture.Select(p => new Num.Vector2(p.x, p.y)).ToList();
            int[] corners = thing.Flat.triangles;
            List<int> triangles = corners.ToList();

            float left = points.Min(p => p.X), right = points.Max(p => p.X), back = points.Min(p => p.Z), front = points.Max(p => p.Z);
            float scale = Math.Min(1f, (thing.Wide ? 1.6f : rack.Shape.Slots[thing.Slot].Width) / Math.Max(0.01f, right - left));
            List<Num.Vector3> hanging = rack.Shape.Hang(points, uv, triangles, thing.Slot, (back + front) / 2f, scale, thing.Wide).Select(p =>
            {
                Vector3 local = part.InverseTransformPoint(item.TransformPoint(new Vector3(p.X, p.Y, p.Z) / size));
                return new Num.Vector3(local.x, local.y, local.z);
            }).ToList();
            thing.Flat.hideFlags |= HideFlags.DontUnloadUnusedAsset; // nothing uses it while the hide hangs, and it's needed again
            draped[name] = shape = (thing.Flat, RackItems.ToMesh(BentPrefix + name, hanging, null, uv, triangles));
        }
        thing.Filter.sharedMesh = shape.bent;
    }

    /// <summary>Drying meat gets darker, in steps. Fish turns brown and shrinks.</summary>
    private static void Darken(Hung thing)
    {
        int shade = thing.Item.m_EvolveItem != null ? Mathf.Clamp((int)(thing.Item.m_EvolveItem.GetEvolveProgressValue() * 8f), 0, 8) : 0;
        if (shade == thing.Shade || thing.Renderer == null)
            return;
        thing.Shade = shade;
        Material skin = thing.Renderer.material;
        if (skin != null && skin.HasProperty("_Color"))
            skin.color = Color.Lerp(Color.white, thing.Kind == Kind.Fish ? DryFish : DryMeat, shade / 8f);
        if (thing.Kind == Kind.Fish && thing.Filter != null)
            thing.Filter.transform.localScale = Vector3.Scale(thing.Size, Vector3.Lerp(Vector3.one, DryFishSize, shade / 8f));
    }

    private static void StartDrying(GearItem item)
    {
        EvolveItem? drying = item.m_EvolveItem;
        if (drying == null)
        {
            drying = item.gameObject.AddComponent<EvolveItem>();
            item.m_EvolveItem = drying;
        }
        drying.m_GearItem = item;
        drying.m_GearItemToBecome = Resources.Load<GameObject>(RackItems.DriedFrom(NameOf(item)) ?? Jerky).GetComponent<GearItem>();
        drying.m_TimeToEvolveGameDays = MeatDays;
        drying.m_RequireIndoors = true;
        drying.m_StartEvolvePercent = 0;
        drying.m_ForceNoAutoEvolve = true;
        drying.m_DoneAutoEvolutionCheck = true;
        item.SetHaltDecay(true); // it dries instead of going bad
    }

    private static bool IsDry(Hung thing) => IsFood(thing.Kind)
        ? thing.Item.m_EvolveItem != null && thing.Item.m_EvolveItem.GetEvolveProgressValue() >= 1f
        : thing.Item.m_EvolveItem == null;

    private static List<GearItem> Carried(Func<string, bool> wanted)
    {
        List<GearItem> found = new();
        var items = GameManager.GetInventoryComponent().m_Items;
        for (int i = 0; i < items.Count; i++)
        {
            GearItem? item = items[i]?.m_GearItem;
            if (item != null && item.m_InProgressCraftItem == null && !item.IsWornOut() && wanted(NameOf(item)))
                found.Add(item);
        }
        return found;
    }

    private static List<GearItem> CarriedFor(Kind kind)
    {
        if (IsFood(kind))
            return Carried(n => KindOf(n) == kind).OrderBy(i => i.GetNormalizedCondition()).ToList(); // what goes bad first, dries first
        return Carried(n => KindOf(n) == kind && !n.EndsWith("Dried", StringComparison.Ordinal))
            .Where(i => i.m_EvolveItem != null).OrderByDescending(i => i.m_EvolveItem.GetEvolveProgressValue()).ToList();
    }

    private static int FreeSlot(Rack rack, Kind kind, bool wide)
    {
        foreach (int slot in SlotsFor(rack, kind, wide))
        {
            if (IsFree(rack, slot, wide))
                return slot;
        }
        return -1;
    }

    private void Hang(Rack rack, int most, params Kind[] kinds)
    {
        AtHome.ForRack();
        int count = 0;
        List<GearItem> all = kinds.SelectMany(CarriedFor).ToList();
        if (kinds.Length > 1)
            all = all.OrderBy(i => i.GetNormalizedCondition()).ToList();
        foreach (GearItem carried in all.OrderBy(i => AtHome.IsLent(i) ? 0 : 1)) // your storage first
        {
            string name = NameOf(carried);
            Kind kind = KindOf(name);
            int units = carried.m_StackableItem != null ? Math.Max(1, carried.m_StackableItem.m_Units) : 1;
            for (; units > 0 && count < most; units--)
            {
                int slot = FreeSlot(rack, kind, IsWide(name));
                if (slot < 0)
                    break;
                GearItem? down = carried.Drop(1, count == 0, false);
                if (down == null)
                    break;
                down.m_BeenInPlayerInventory = true;
                down.m_HasBeenOwnedByPlayer = true;
                Attach(rack, down, kind, name, slot);
                count++;
            }
        }
        log.Msg($"Hung {count} thing(s) on the {(rack.ForMeat ? "drying" : "hide")} rack.");
    }

    private void Take(Rack rack, bool onlyDry)
    {
        PlayerManager player = GameManager.GetPlayerManagerComponent();
        float calories = 0f, condition = 0f, fishCalories = 0f;
        int cut = 0, fish = 0;
        bool loud = true;

        // the jerky is in the backpack before any meat leaves the rack, so a failure can't cost you the meat
        List<Hung> meat = rack.Things.Where(h => h.Item != null && h.Kind == Kind.Meat && IsDry(h) && !h.Item.IsWornOut()).ToList();
        int pieces = 0;
        if (meat.Count > 0)
        {
            calories = meat.Sum(h => h.Item.m_FoodItem.m_CaloriesRemaining * Kept(NameOf(h.Item)));
            condition = meat.Sum(h => h.Item.GetNormalizedCondition());
            cut = meat.Count;
            pieces = GiveJerky(player, calories, condition / cut);
            foreach (Hung thing in meat)
            {
                rack.Things.Remove(thing);
                GearManager.DestroyGearObject(thing.Item.gameObject);
            }
        }

        foreach (Hung thing in rack.Things.Where(h => h.Item != null && (!onlyDry || IsDry(h))).ToList())
        {
            GearItem item = thing.Item;
            bool dry = IsDry(thing);
            rack.Things.Remove(thing);
            if (thing.Kind == Kind.Fish && dry && !item.IsWornOut())
            {
                fishCalories += GiveDriedFish(player, item);
                fish++;
                GearManager.DestroyGearObject(item.gameObject);
                continue;
            }

            if (thing.Filter != null && thing.Flat != null)
                thing.Filter.sharedMesh = thing.Flat;
            if (IsFood(thing.Kind))
            {
                if (thing.Kind == Kind.Fish && thing.Filter != null)
                    thing.Filter.transform.localScale = thing.Size;
                if (thing.Shade > 0 && thing.Renderer != null && thing.Renderer.material.HasProperty("_Color"))
                    thing.Renderer.material.color = Color.white;
                EvolveItem? drying = item.m_EvolveItem;
                item.m_EvolveItem = null;
                if (drying != null)
                    UnityEngine.Object.DestroyImmediate(drying);
                item.SetHaltDecay(false);
                item.InitializeLastUpdatedTodHours();
            }
            item.ToggleColliders(true);
            player.ProcessPickupItemInteraction(item, false, !loud);
            loud = false;
        }
        List<string> got = new();
        if (cut > 0)
            got.Add($"Jerky ({pieces})");
        if (fish > 0)
            got.Add($"{(cut > 0 ? "dried" : "Dried")} fish ({fish})");
        if (got.Count == 0)
            return;
        string what = FormattableString.Invariant($"{string.Join(", ", got)}: {calories + fishCalories:#,0} calories");
        HUDMessage.AddMessage(what, 4f, false, true);
        log.Msg($"Took down {what}.");
    }

    /// <summary>A dried fish stays whole, so each one keeps the calories and the freshness it was hung with. Returns its calories.</summary>
    private static float GiveDriedFish(PlayerManager player, GearItem raw)
    {
        string name = RackItems.DriedFrom(NameOf(raw)) ?? throw new InvalidOperationException($"{raw.name} doesn't dry.");
        float calories = raw.m_FoodItem.m_CaloriesRemaining * FoodKept;
        GearItem? dried = player.InstantiateItemInPlayerInventoryWithCondition(name, 1, Mathf.Clamp01(raw.GetNormalizedCondition()), true);
        if (dried == null)
            throw new InvalidOperationException($"The game gave no {name}.");
        // the game rolls a weight of its own first
        dried.m_WeightKG = calories / RackItems.DriedCaloriesPerKG;
        dried.m_FoodItem.m_CaloriesTotal = dried.m_FoodItem.m_CaloriesRemaining = calories;
        return calories;
    }

    /// <summary>
    /// How much of the meat is left after drying. Jerky never carries the parasites of wolf and bear meat, so more of
    /// those is trimmed away.
    /// </summary>
    private static float Kept(string name) => name.EndsWith("Wolf", StringComparison.Ordinal) || name.EndsWith("Bear", StringComparison.Ordinal) ? 0.5f : FoodKept;

    /// <summary>Returns how many pieces it made. All of them or none: if one can't be made, those made so far are taken back.</summary>
    private static int GiveJerky(PlayerManager player, float calories, float condition)
    {
        List<GearItem> made = new();
        try
        {
            for (float left = calories; left > (made.Count == 0 ? 0f : 25f); left -= JerkyCalories)
            {
                GearItem? jerky = player.InstantiateItemInPlayerInventoryWithCondition(Jerky, 1, Mathf.Clamp01(condition), true);
                if (jerky == null)
                    throw new InvalidOperationException("The game gave no jerky.");
                made.Add(jerky);
                if (jerky.m_FoodItem != null)
                {
                    // the game saves both numbers, and on loading keeps the total at least as high as what's left
                    jerky.m_FoodItem.m_CaloriesTotal = JerkyCalories;
                    jerky.m_FoodItem.m_CaloriesRemaining = Math.Min(JerkyCalories, left); // the last one is what's left over
                }
            }
        }
        catch
        {
            foreach (GearItem jerky in made.Where(j => j != null && j.m_StackableItem == null)) // never a pile you had before
                GameManager.GetInventoryComponent().DestroyGear(jerky.gameObject);
            throw;
        }
        return made.Count;
    }

    // ---- what the game asks

    private void Open(Rack rack)
    {
        AtHome.ForRack();
        choices.Clear();
        var list = new Il2CppSystem.Collections.Generic.List<Panel_ActionPicker.ActionPickerItemData>();
        void Offer(string sprite, string word, Action what)
        {
            Il2CppSystem.Action choice = (Action)(() => chosen = what);
            choices.Add(choice);
            list.Add(new Panel_ActionPicker.ActionPickerItemData(sprite, "HOMESTORAGE_" + word, choice));
        }

        bool CanHang(Kind kind) => CarriedFor(kind).Any(i => FreeSlot(rack, kind, IsWide(NameOf(i))) >= 0);
        if (rack.ForMeat)
        {
            // five choices at most, or the game's menu runs out of places
            bool meat = CanHang(Kind.Meat), fish = CanHang(Kind.Fish);
            if (meat || fish)
                Offer("ico_climb", "HangOne", () => Hang(rack, 1, Kind.Meat, Kind.Fish));
            if (meat)
                Offer("ico_skills_carcassHarvesting", fish ? "HangMeat" : "FillRack", () => Hang(rack, 9, Kind.Meat));
            if (fish)
                Offer("ico_skills_iceFishing", meat ? "HangFish" : "FillRack", () => Hang(rack, 9, Kind.Fish));
        }
        else
        {
            if (CanHang(Kind.Hide))
                Offer("ico_xpModeChallengeHuntedPart2", "HangHides", () => Hang(rack, 2, Kind.Hide));
            if (CanHang(Kind.Small))
                Offer("ico_inv_Materials", "HangGuts", () => Hang(rack, 4, Kind.Small));
        }
        if (rack.Things.Any(IsDry))
            Offer("ico_hourGlass", "TakeDry", () => Take(rack, true));
        if (rack.Things.Count > 0)
            Offer("ico_TechnicalBackpack", "TakeAll", () => Take(rack, false));
        else
            Offer("ico_TechnicalBackpack", "PickUp", () => PickUp(rack));

        if (InterfaceManager.TryGetPanel(out Panel_ActionPicker panel) && panel != null)
            panel.ShowActionPicker(rack.Item.gameObject, list.Cast<Il2CppSystem.Collections.Generic.IEnumerable<Panel_ActionPicker.ActionPickerItemData>>());
    }

    private static void PickUp(Rack rack) => GameManager.GetPlayerManagerComponent().ProcessPickupItemInteraction(rack.Item, false, false);

    private Rack? RackOf(GearItem? item)
    {
        if (item == null || !RackItems.IsRack(NameOf(item)) || !LiesInWorld(item) || item.m_InProgressCraftItem != null)
            return null;
        if (!racks.ContainsKey(item.Pointer))
            Look(); // just put down
        return racks.TryGetValue(item.Pointer, out Rack? rack) ? rack : null;
    }

    private string Describe(Rack rack)
    {
        List<Hung> things = rack.Things.Where(h => h.Item != null).ToList();
        if (things.Count == 0)
            return "(Empty)";
        int dry = things.Count(IsDry);
        List<EvolveItem> wet = things.Where(h => !IsDry(h) && h.Item.m_EvolveItem != null).Select(h => h.Item.m_EvolveItem).ToList();
        List<string> parts = new();
        if (dry > 0)
            parts.Add($"{dry} dried");
        if (wet.Count > 0)
            parts.Add(wet[0].CanEvolve() ? $"{wet.Count} drying, {Mathf.FloorToInt(wet.Max(e => e.GetEvolveProgressValue()) * 100f)}%" : $"{wet.Count} hanging, needs shelter");
        return "(" + string.Join(", ", parts) + ")";
    }

    private static bool OnUse(GearItem pickupItem, ref bool __result)
    {
        if (current == null || current.stopped)
            return true;
        try
        {
            Rack? rack = current.RackOf(pickupItem);
            if (rack == null)
                return true;
            current.Open(rack);
            __result = true;
            return false;
        }
        catch (Exception ex)
        {
            current.log.Error($"The rack's menu didn't open: {ex}");
            return true;
        }
    }

    private static bool OnMove(GameObject objectToPlace, ref bool __result)
    {
        if (current == null || current.stopped || objectToPlace == null)
            return true;
        try
        {
            Rack? rack = current.RackOf(objectToPlace.GetComponent<GearItem>());
            if (rack == null || rack.Things.Count == 0)
                return true;
            HUDMessage.AddMessage("Cannot move a rack with things on it", 3f, false, true);
            GameAudioManager.PlayGUIError();
            __result = false;
            return false;
        }
        catch (Exception ex)
        {
            current.log.Error($"Couldn't tell whether the rack is empty: {ex}");
            return true;
        }
    }

    /// <summary>Raw meat and fish don't dry in the game. This adds that part again before the game reads how far it got.</summary>
    private static void OnLoad(GearItem __instance, string text)
    {
        if (current == null || text == null || !text.Contains("m_EvolveItemSerialized\":\"", StringComparison.Ordinal))
            return;
        try
        {
            if (IsFood(KindOf(NameOf(__instance))))
                StartDrying(__instance);
        }
        catch (Exception ex)
        {
            current.log.Error($"A piece of meat or fish starts drying from the beginning again: {ex}");
        }
    }

    /// <summary>Dried meat and fish stay on the rack until you take them down.</summary>
    private static bool OnDone(EvolveItem __instance)
    {
        if (!IsFood(KindOf(Bare(__instance.gameObject.name ?? ""))))
            return true;
        __instance.enabled = false;
        return false;
    }

    private static void OnHover(GearItem __instance, ref string __result)
    {
        if (current == null || current.stopped)
            return;
        try
        {
            Rack? rack = current.RackOf(__instance);
            if (rack != null)
                __result = __result + "\n" + current.Describe(rack);
        }
        catch (Exception ex)
        {
            current.stopped = true;
            current.log.Error($"The racks stopped until the next launch after an unexpected problem: {ex}");
        }
    }
}
