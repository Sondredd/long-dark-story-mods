using System;
using System.Collections.Generic;
using System.Linq;

namespace HomeStorage;

/// <summary>Moves things between your backpack and the boxes at home. Each move either happens or leaves the thing where it was.</summary>
internal interface IMover<TItem, TBox>
{
    bool IsCarried(TItem item);
    void Take(TItem item, TBox from);
    /// <summary>False when the box is gone. The thing stays in the backpack then.</summary>
    bool PutAway(TItem item, TBox to);
}

/// <summary>
/// Things from your storage that are in the backpack while you work. What's still there afterwards goes home, and
/// what was used up or taken out of the backpack is no longer on the list.
/// </summary>
internal sealed class Loan<TItem, TBox>
{
    private readonly IMover<TItem, TBox> mover;
    private readonly List<(TItem item, TBox home)> lent = new();

    public Loan(IMover<TItem, TBox> mover) => this.mover = mover;

    public IEnumerable<TItem> Items => lent.Select(l => l.item);
    public int Count => lent.Count;
    public void Forget() => lent.Clear();

    public void Begin(IEnumerable<(TItem item, TBox home)> things)
    {
        foreach ((TItem item, TBox home) in things)
        {
            mover.Take(item, home);
            lent.Add((item, home));
        }
    }

    /// <summary>How many went home, and how many had to stay in the backpack.</summary>
    public (int home, int kept) End()
    {
        int home = 0, kept = 0;
        List<(TItem item, TBox home)> all = lent.ToList();
        lent.Clear();
        foreach ((TItem item, TBox box) in all)
        {
            if (!mover.IsCarried(item))
                continue;
            bool put;
            try
            {
                put = mover.PutAway(item, box);
            }
            catch
            {
                put = false; // one thing that can't go home must not keep the others
            }
            if (put)
                home++;
            else
                kept++;
        }
        return (home, kept);
    }
}

/// <summary>The short lines the mod shows. Worded like the game: "items", no full stop.</summary>
internal static class Notes
{
    public static string Stored(int done, int noRoom)
    {
        if (done <= 0)
            return noRoom > 0 ? "No room in the storage" : "Nothing to store";
        string stored = $"Stored {done} {(done == 1 ? "item" : "items")}";
        return noRoom > 0 ? $"{stored}, no room for {noRoom}" : stored;
    }

    public static string Saved(int items) => $"Preset saved: {items} {(items == 1 ? "item" : "items")}";

    public static string PresetDone(int stored, int taken) =>
        stored == 0 && taken == 0 ? "Nothing to move" : $"Preset: {stored} stored, {taken} taken";

    public static string Full(int left) => $"Storage is full, {left} {(left == 1 ? "item stays" : "items stay")} with you";

    public static string Missing(IReadOnlyList<(string name, int amount)> kinds)
    {
        IEnumerable<string> parts = kinds.Take(4).Select(k => k.amount > 1 ? $"{k.name} x{k.amount}" : k.name);
        return "Not in storage: " + string.Join(", ", parts) + (kinds.Count > 4 ? $" and {kinds.Count - 4} more" : "");
    }

    /// <summary>What has finished on the racks since the last note. Null when there's nothing new.</summary>
    public static string? Ready(int jerky, int fish, int hides, int guts, int pelts)
    {
        List<string> food = new(), cured = new();
        if (jerky > 0)
            food.Add("jerky");
        if (fish > 0)
            food.Add("dried fish");
        Count(hides, "hide");
        Count(guts, "gut");
        Count(pelts, "pelt");
        if (food.Count + cured.Count == 0)
            return null;
        if (food.Count + cured.Count > 1)
            return "Ready on the racks: " + string.Join(", ", food.Concat(cured));
        return food.Count == 1 ? char.ToUpperInvariant(food[0][0]) + food[0].Substring(1) + " is ready" : cured[0] + " cured";

        void Count(int n, string word)
        {
            if (n > 0)
                cured.Add($"{n} {word}{(n == 1 ? "" : "s")}");
        }
    }
}

/// <summary>What using the preset does: pieces to take from each pile of the storage and to put away from each carried pile.</summary>
internal sealed record PresetPlan(int[] Take, int[] Store, Dictionary<string, int> Missing, int NoRoom);

/// <summary>
/// One line of a ready-made preset: so many of the first of these kinds that you have. Optional ones are never named
/// as missing. With: only if the preset also carries that kind, like rounds for the gun it chose.
/// </summary>
internal sealed record PresetLine(string[] Kinds, int Amount, bool Optional = false, string[]? With = null);

internal static class Sharing
{
    /// <summary>
    /// Turns a ready-made preset into kinds and amounts for what you own: what you already carry comes first, then
    /// the storage, each in the order the kinds are listed. What nobody has is asked for as the first kind.
    /// </summary>
    public static Dictionary<string, int> Resolve(IReadOnlyList<PresetLine> lines, IReadOnlyDictionary<string, int> carried, IReadOnlyDictionary<string, int> stored)
    {
        Dictionary<string, int> want = new(), freeCarried = new(carried), freeStored = new(stored);
        foreach (PresetLine line in lines)
        {
            if (line.With != null && !line.With.Any(k => want.GetValueOrDefault(k) > 0))
                continue;
            int left = line.Amount;
            foreach (Dictionary<string, int> from in new[] { freeCarried, freeStored })
            {
                foreach (string kind in line.Kinds)
                {
                    int use = Math.Min(left, Math.Max(0, from.GetValueOrDefault(kind)));
                    if (use <= 0)
                        continue;
                    from[kind] -= use;
                    want[kind] = want.GetValueOrDefault(kind) + use;
                    left -= use;
                }
            }
            if (left > 0 && !line.Optional)
                want[line.Kinds[0]] = want.GetValueOrDefault(line.Kinds[0]) + left;
        }
        return want;
    }

    public static Dictionary<string, int> ReadPreset(string? text)
    {
        Dictionary<string, int> want = new();
        foreach (string part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = part.LastIndexOf('=');
            if (at > 0 && int.TryParse(part.Substring(at + 1), out int amount) && amount > 0)
                want[part.Substring(0, at).Trim()] = amount;
        }
        return want;
    }

    /// <summary>
    /// First what the preset lacks comes out of the storage, which also makes room there. Then whatever you carry
    /// beyond the preset goes in, as far as there's room; of a pile, as many pieces as fit. A thing you can't put
    /// away right now (keep) counts as carried and stays.
    /// </summary>
    public static PresetPlan Preset(IReadOnlyDictionary<string, int> want, IReadOnlyList<(string kind, int units, float kgEach, bool keep)> carried,
        IReadOnlyList<(string kind, int units, float kgEach)> stored, float room)
    {
        int[] take = new int[stored.Count], store = new int[carried.Count];
        Dictionary<string, int> have = new(), missing = new();
        foreach ((string kind, int units, _, _) in carried)
            have[kind] = have.GetValueOrDefault(kind) + units;

        foreach ((string kind, int amount) in want)
        {
            int need = amount - have.GetValueOrDefault(kind);
            for (int i = 0; i < stored.Count && need > 0; i++)
            {
                if (stored[i].kind != kind)
                    continue;
                take[i] = Math.Min(need, Math.Max(0, stored[i].units));
                need -= take[i];
                room += take[i] * Math.Max(0f, stored[i].kgEach);
            }
            if (need > 0)
                missing[kind] = need;
        }

        int noRoom = 0;
        Dictionary<string, int> extra = have.ToDictionary(h => h.Key, h => h.Value - want.GetValueOrDefault(h.Key));
        for (int i = 0; i < carried.Count; i++)
        {
            (string kind, int units, float kgEach, bool keep) = carried[i];
            int go = Math.Min(units, extra[kind]);
            if (keep || go <= 0)
                continue;
            extra[kind] -= go;
            float kg = Math.Max(0f, kgEach);
            int fits = kg <= 0f ? go : Math.Min(go, (int)Math.Floor((room + 0.001f) / kg));
            fits = Math.Max(0, fits);
            store[i] = fits;
            room -= fits * kg;
            noRoom += go - fits;
        }
        return new PresetPlan(take, store, missing, noRoom);
    }

    /// <summary>
    /// The box a new thing goes to: one with the same kind of thing first, then the emptiest. -1 when it fits nowhere.
    /// </summary>
    public static int Choose(float kg, IReadOnlyList<(float used, float capacity, bool same)> boxes)
    {
        int best = -1;
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].capacity <= 0f || boxes[i].used + kg > boxes[i].capacity + 0.001f)
                continue;
            if (best < 0 || (boxes[i].same && !boxes[best].same) || (boxes[i].same == boxes[best].same && Fill(boxes[i]) < Fill(boxes[best])))
                best = i;
        }
        return best;

        static float Fill((float used, float capacity, bool same) box) => box.used / box.capacity;
    }

    /// <summary>
    /// How much to take from each pile of the storage before anything you carry is touched. What's missing after that
    /// comes from you.
    /// </summary>
    public static float[] TakeFirst(IReadOnlyList<float> storage, float need)
    {
        float[] take = new float[storage.Count];
        for (int i = 0; i < storage.Count && need > 0f; i++)
        {
            take[i] = Math.Min(Math.Max(0f, storage[i]), need);
            need -= take[i];
        }
        return take;
    }

    /// <summary>The same for things that come in pieces.</summary>
    public static int[] TakeFirst(IReadOnlyList<int> storage, int need)
    {
        int[] take = new int[storage.Count];
        for (int i = 0; i < storage.Count && need > 0; i++)
        {
            take[i] = Math.Min(Math.Max(0, storage[i]), need);
            need -= take[i];
        }
        return take;
    }

    /// <summary>
    /// Several piles of one kind become one: the biggest stays and gets all the pieces. Its condition is the average
    /// over every piece, so nothing is gained and nothing lost.
    /// </summary>
    public static (int keep, int units, float condition) Join(IReadOnlyList<(int units, float condition)> piles)
    {
        int keep = 0, units = 0;
        double sum = 0;
        for (int i = 0; i < piles.Count; i++)
        {
            if (piles[i].units > piles[keep].units)
                keep = i;
            units += piles[i].units;
            sum += (double)piles[i].units * piles[i].condition;
        }
        return (keep, units, units > 0 ? (float)(sum / units) : 0f);
    }

    /// <summary>
    /// What a quick stack puts away: each carried thing of a kind the storage already holds, unless you keep it or
    /// there's no room left. Lighter things still go in after one that didn't fit.
    /// </summary>
    public static bool[] Stack(IReadOnlyList<(string kind, float kg, bool keep)> carried, ISet<string> stored, float room, out bool[] noRoom)
    {
        bool[] goes = new bool[carried.Count];
        noRoom = new bool[carried.Count];
        for (int i = 0; i < carried.Count; i++)
        {
            if (carried[i].keep || !stored.Contains(carried[i].kind))
                continue;
            float kg = Math.Max(0f, carried[i].kg);
            if (kg > room + 0.001f)
            {
                noRoom[i] = true;
                continue;
            }
            goes[i] = true;
            room -= kg;
        }
        return goes;
    }

    /// <summary>
    /// How much of the lent water goes back to each box. Water from the storage is used before your own, and never
    /// more goes back than was lent.
    /// </summary>
    public static float[] WaterBack(float ownBefore, IReadOnlyList<float> lent, float now)
    {
        float left = Math.Clamp(now - ownBefore, 0f, lent.Sum());
        float[] back = new float[lent.Count];
        for (int i = 0; i < lent.Count; i++)
        {
            back[i] = Math.Min(left, lent[i]);
            left -= back[i];
        }
        return back;
    }
}
