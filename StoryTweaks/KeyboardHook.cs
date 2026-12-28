using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace StoryTweaks;

/// <summary>
/// Catches Caps Lock before Windows does, so pressing it in the game doesn't switch capitals on. It only acts while the
/// game's window is in front and the game uses the key. Nothing in Windows is changed: when the game closes, in
/// whatever way, Windows drops this by itself.
/// It runs on its own thread, because Windows waits for it at every key, also while the game is loading.
/// </summary>
internal static class KeyboardHook
{
    private const int LowLevelKeyboard = 13, CapsLockKey = 0x14, Injected = 0x10;
    private const int KeyDown = 0x100, KeyUp = 0x101, SystemKeyDown = 0x104, SystemKeyUp = 0x105, Quit = 0x12;

    private static readonly HookProc callback = OnKey; // kept here so it isn't cleaned up while Windows uses it
    private static readonly uint ourProcess = (uint)Environment.ProcessId;

    private static Thread? thread;
    private static IntPtr hook;
    private static uint threadId;
    private static volatile bool wanted, down;
    private static volatile int downs, error;
    private static long downAt;

    /// <summary>Whether the game uses Caps Lock now. The first time, this starts the hook.</summary>
    public static bool Wanted
    {
        get => wanted;
        set
        {
            wanted = value;
            if (!value || thread != null)
                return;
            thread = new Thread(Run) { IsBackground = true, Name = "StoryTweaks Caps Lock" };
            thread.Start();
        }
    }

    public static bool IsDown => down;
    public static int Downs => downs;
    public static long DownAt => Interlocked.Read(ref downAt);

    /// <summary>The Windows error if the hook couldn't start, otherwise 0.</summary>
    public static int Error => error;

    /// <summary>Whether the listening thread exists.</summary>
    public static bool Running => thread != null;

    public static void Stop()
    {
        wanted = false;
        Thread? old = thread;
        if (old == null)
            return;
        // a thread that only just started has no id yet: try again at the next call
        if (threadId == 0 && old.IsAlive)
            return;
        if (old.IsAlive && PostThreadMessageW(threadId, Quit, IntPtr.Zero, IntPtr.Zero) && !old.Join(500))
            return;
        if (old.IsAlive)
            return;
        down = false;
        threadId = 0;
        hook = IntPtr.Zero;
        thread = null; // the next use starts a new one
    }

    private static void Run()
    {
        try
        {
            threadId = GetCurrentThreadId();
            hook = SetWindowsHookExW(LowLevelKeyboard, callback, GetModuleHandleW(null), 0);
            if (hook == IntPtr.Zero)
            {
                error = Math.Max(1, Marshal.GetLastWin32Error());
                return;
            }
            while (GetMessageW(out _, IntPtr.Zero, 0, 0) > 0)
            {
            }
            UnhookWindowsHookEx(hook);
        }
        catch (Exception)
        {
            error = 1; // without the hook the key works as it did before
        }
    }

    private static IntPtr OnKey(int code, IntPtr message, ref KeyInfo key)
    {
        if (code == 0 && key.Code == CapsLockKey && (key.Flags & Injected) == 0 && Take((int)message))
            return (IntPtr)1;
        return CallNextHookEx(hook, code, message, ref key);
    }

    /// <summary>Returns true when the key is for the game, so Windows shouldn't get it.</summary>
    private static bool Take(int message)
    {
        if (message is KeyDown or SystemKeyDown)
        {
            if (down)
                return true; // the key repeats while it is held
            if (!wanted || !GameInFront())
                return false;
            Interlocked.Exchange(ref downAt, Environment.TickCount64);
            down = true;
            downs++;
            return true;
        }
        if (message is KeyUp or SystemKeyUp && down)
        {
            down = false; // also after switching windows, because Windows never got the press
            return true;
        }
        return false;
    }

    private static bool GameInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint process);
        return process == ourProcess;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInfo
    {
        public uint Code, Scan, Flags, Time;
        public UIntPtr Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public IntPtr Window;
        public uint Id;
        public IntPtr W, L;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    private delegate IntPtr HookProc(int code, IntPtr message, ref KeyInfo key);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int type, HookProc callback, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, ref KeyInfo key);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Message message, IntPtr window, uint first, uint last);

    [DllImport("user32.dll")]
    private static extern bool PostThreadMessageW(uint thread, uint message, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? name);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
