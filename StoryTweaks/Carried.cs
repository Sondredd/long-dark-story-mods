using System.Globalization;
using Il2Cpp;
using MelonLoader;

namespace StoryTweaks;

/// <summary>
/// On the backpack screen: the calories of all the food you carry and the litres of water, safe and not yet boiled.
/// Only adds up what the items say themselves. What you see is made by <see cref="BackpackUi"/>.
/// </summary>
internal static class Carried
{
    private static MelonPreferences_Entry<bool> wanted = null!;
    private static bool open;

    public static void Install(MelonPreferences_Category category)
    {
        wanted = category.CreateEntry("BackpackTotals", true, "Calories and water in the backpack",
            "The backpack shows the calories of all food you carry, and the litres of water [live]");
    }

    /// <summary>Four times a second while you play.</summary>
    public static void Tick()
    {
        Panel_Inventory? page = wanted.Value && InterfaceManager.TryGetPanel(out Panel_Inventory found) && found != null && found.IsEnabled() ? found : null;
        if (page == null)
        {
            Close();
            return;
        }
        Inventory bag = GameManager.GetInventoryComponent();
        float calories = 0f;
        for (int i = 0; i < bag.m_Items.Count; i++)
        {
            GearItem? item = bag.m_Items[i]?.m_GearItem;
            FoodItem? food = item == null ? null : item.m_FoodItem;
            if (food == null || item!.IsWornOut())
                continue; // ruined food can't be eaten
            StackableItem? pile = item.m_StackableItem;
            calories += System.Math.Max(0f, food.m_CaloriesRemaining) * (pile != null ? System.Math.Max(1, pile.m_Units) : 1);
        }
        // the fields, not the game's getters: those make an empty bottle when there's none
        float safe = Litres(bag.m_WaterSupplyPotable), unsafeOnes = Litres(bag.m_WaterSupplyNotPotable);
        open = true;
        BackpackUi.Show(page,
            string.Create(CultureInfo.InvariantCulture, $"{System.MathF.Round(calories):0} kcal"),
            string.Create(CultureInfo.InvariantCulture, $"{safe:0.00} L"),
            unsafeOnes >= 0.005f ? string.Create(CultureInfo.InvariantCulture, $"{unsafeOnes:0.00} L") : "");
    }

    public static void Close()
    {
        if (!open)
            return;
        open = false;
        BackpackUi.Hide();
    }

    private static float Litres(GearItem? bottle)
    {
        WaterSupply? water = bottle == null ? null : bottle.m_WaterSupply;
        return water == null ? 0f : System.Math.Max(0f, water.m_VolumeInLiters);
    }
}
