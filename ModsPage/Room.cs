using System;
using System.Collections.Generic;
using Il2Cpp;
using UnityEngine;

namespace ModsPage;

/// <summary>
/// Room for one more line in a menu of the game. The game makes exactly eight lines for each menu, and from the main menu
/// Options uses all eight, so its own AddItem refuses a ninth. The line made here is built from the game's own part and
/// belongs to that one menu. The list is fixed at its lower end, so it grows upwards.
/// </summary>
internal static class Room
{
    private static readonly List<Action> clicks = new(); // kept, so that a line never calls something that is gone

    /// <summary>Makes sure that the menu can show the given number of lines.</summary>
    public static void For(BasicMenu menu, int lines)
    {
        Il2CppSystem.Collections.Generic.List<BasicMenu.BasicMenuItemView> views = menu.m_MenuItems;
        if (views == null || menu.m_MenuGrid == null || menu.m_BasicMenuItemPrefab == null)
            return;
        while (views.Count < lines)
            views.Add(Make(menu, views.Count));
    }

    private static BasicMenu.BasicMenuItemView Make(BasicMenu menu, int index)
    {
        Transform grid = menu.m_MenuGrid.transform;
        Transform? twin = grid.childCount > 0 ? grid.GetChild(0) : null;
        GameObject line = NGUITools.AddChild(grid.gameObject, menu.m_BasicMenuItemPrefab);
        line.name = "MenuItem" + index;
        if (twin != null)
        {
            line.layer = twin.gameObject.layer;
            line.transform.localScale = twin.localScale;
            line.transform.localRotation = twin.localRotation;
        }
        BasicMenuItem item = line.GetComponent<BasicMenuItem>();
        BasicMenu.BasicMenuItemView? view = item == null ? null : item.m_View;
        if (view == null || view.m_Button == null || view.m_Display == null)
        {
            UnityEngine.Object.Destroy(line);
            throw new InvalidOperationException("The menu's line has another shape than expected.");
        }
        Listen(view.m_Button.onClick, () => menu.OnItemClicked(index));
        if (view.m_DoubleClickButton != null)
            Listen(view.m_DoubleClickButton.m_OnDoubleClick, () => menu.OnItemDoubleClicked(index));
        view.m_Display.SetActive(false); // the menu switches on what it uses
        return view;
    }

    private static void Listen(Il2CppSystem.Collections.Generic.List<EventDelegate>? list, Action click)
    {
        if (list == null)
            return;
        clicks.Add(click);
        EventDelegate.Add(list, Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<EventDelegate.Callback>(click));
    }
}
