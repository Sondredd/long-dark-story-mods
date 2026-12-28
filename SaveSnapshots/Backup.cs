using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SaveSnapshots;

/// <summary>
/// Copies the save folder into a dated folder somewhere else, checks the copy, and thins out old copies.
/// No game code in here, so it runs in a test as it does in the game.
///
/// The save folder is only ever listed and opened for reading. Everything this class creates, changes or
/// deletes lies under the backup folder, and it refuses to work when one of the two folders is inside the other.
/// </summary>
public static class Backup
{
    public const string ListName = "backup.txt";
    public const string NoteName = "How to restore.txt";
    private const string Stamp = "yyyy-MM-dd HH-mm-ss";
    private const string Unfinished = ".incomplete";
    private const int WholeInMemory = 64 * 1024 * 1024;

    public sealed class Options
    {
        /// <summary>The newest copies that always stay.</summary>
        public int Keep = 10;
        /// <summary>For this many days with a copy, the first copy of the day stays too.</summary>
        public int Days = 14;
        public Func<DateTime> Now = () => DateTime.Now;
        /// <summary>Makes a second name for a file that's already in the backup folder. False when the drive can't.</summary>
        public Func<string, string, bool> Link = WindowsLink;
        /// <summary>Called between the steps of copying one file. Only tests use it, to change files at a bad moment.</summary>
        public Action<string> Between;
        public int Tries = 3;
        public int PauseMs = 1500;
    }

    public enum Outcome { Made, Unchanged, NoSaves, Failed }

    public sealed class Result
    {
        public Outcome Outcome;
        public string Text = "";
        public string Folder = "";
        public int Files, Linked, Removed, Kept;
        public long Bytes;
        public double Ms;
    }

    public sealed class Entry
    {
        public string Path = "", Hash = "";
        public long Length, Time;
    }

    private sealed class Copy
    {
        public string Folder = "", Name = "";
        public DateTime Taken;
        public Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class Changed : Exception
    {
        public Changed(string what) : base(what) { }
    }

    public static Result Run(string saves, string root, Options options = null)
    {
        options ??= new Options();
        System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
        Result result = new();
        try
        {
            saves = Full(saves);
            root = Full(root);
            if (Inside(root, saves) || Inside(saves, root))
                return End(result, Outcome.Failed, $"The backup folder and the save folder must lie apart. Nothing was copied. ({root})", watch);
            if (!Directory.Exists(saves) || List(saves).Count == 0)
                return End(result, Outcome.NoSaves, $"No saves yet in {saves}.", watch);

            Directory.CreateDirectory(root);
            WriteNote(root, saves);
            foreach (string left in Directory.GetDirectories(root, "*" + Unfinished))
                if (IsStamp(System.IO.Path.GetFileName(left)[..^Unfinished.Length]))
                    Remove(left);

            List<Copy> copies = Copies(root);
            Copy last = copies.Count > 0 ? copies[^1] : null;
            string why = "";
            for (int attempt = 1; attempt <= options.Tries; attempt++)
            {
                List<Entry> now = List(saves);
                if (last != null && Same(now, last.Entries))
                {
                    result.Kept = copies.Count;
                    return End(result, Outcome.Unchanged, $"Saves are the same as in the copy of {last.Name}. No new copy needed.", watch);
                }
                long size = now.Sum(e => e.Length);
                long free = Free(root);
                if (free >= 0 && free < size * 2 + 1024L * 1024 * 1024)
                    return End(result, Outcome.Failed, $"Too little room on the backup drive ({free / 1048576} MB free, saves are {size / 1048576} MB). No copy made; the older copies are untouched.", watch);

                string name = options.Now().ToString(Stamp, CultureInfo.InvariantCulture);
                if (Directory.Exists(System.IO.Path.Combine(root, name)))
                    return End(result, Outcome.Unchanged, $"A copy named {name} exists already.", watch);
                string work = System.IO.Path.Combine(root, name + Unfinished);
                try
                {
                    Remove(work);
                    string into = System.IO.Path.Combine(work, System.IO.Path.GetFileName(saves));
                    Directory.CreateDirectory(into);
                    int linked = 0;
                    List<Entry> done = new();
                    foreach (Entry entry in now)
                        done.Add(One(saves, into, entry, last, options, ref linked));
                    // Anything written, added or removed while we copied means the files may not belong together.
                    List<Entry> after = List(saves);
                    if (!Same(after, done.ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase)))
                        throw new Changed("the saves changed while they were copied");

                    WriteList(work, saves, done, options.Now());
                    if (Read(work) == null)
                        throw new IOException("the list of the copy can't be read back");
                    string final = System.IO.Path.Combine(root, name);
                    Directory.Move(work, final);

                    result.Folder = final;
                    result.Files = done.Count;
                    result.Linked = linked;
                    result.Bytes = done.Sum(e => e.Length);
                    result.Removed = Thin(root, options, out result.Kept);
                    return End(result, Outcome.Made,
                        $"Saves copied to {final}: {done.Count} files, {result.Bytes / 1048576.0:0.#} MB, all checked" +
                        (linked > 0 ? $" ({linked} unchanged ones share their space with the copy before)" : "") +
                        $". {result.Kept} copies kept" + (result.Removed > 0 ? $", {result.Removed} old removed." : "."), watch);
                }
                catch (Exception ex) when (ex is Changed or IOException or UnauthorizedAccessException)
                {
                    why = ex.Message;
                    try { Remove(work); } catch { }
                    if (attempt < options.Tries)
                        Thread.Sleep(options.PauseMs);
                }
            }
            result.Kept = copies.Count;
            return End(result, Outcome.Failed, $"No copy this time: {why}. The older copies are untouched.", watch);
        }
        catch (Exception ex)
        {
            return End(result, Outcome.Failed, $"No copy this time: {ex.GetType().Name}: {ex.Message}. The older copies are untouched.", watch);
        }
    }

    private static Result End(Result result, Outcome outcome, string text, System.Diagnostics.Stopwatch watch)
    {
        result.Outcome = outcome;
        result.Text = text;
        result.Ms = watch.Elapsed.TotalMilliseconds;
        return result;
    }

    // ---------- one file ----------

    /// <summary>Puts one save file into the new copy and proves it's the same, byte for byte.</summary>
    private static Entry One(string saves, string into, Entry entry, Copy last, Options options, ref int linked)
    {
        string target = System.IO.Path.Combine(into, entry.Path);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);

        // Same size and time as last time: the save wasn't written since. Take it from our last copy and leave the save alone.
        if (last != null && last.Entries.TryGetValue(entry.Path, out Entry old) && old.Length == entry.Length && old.Time == entry.Time)
        {
            string ours = System.IO.Path.Combine(last.Folder, System.IO.Path.GetFileName(saves), old.Path);
            try
            {
                bool link = false;
                if (File.Exists(ours))
                {
                    try { link = options.Link(target, ours); } catch { }
                    if (!link)
                        File.Copy(ours, target, false);
                    if (HashOf(target, out long length) == old.Hash && length == old.Length)
                    {
                        if (link)
                            linked++;
                        return new Entry { Path = entry.Path, Hash = old.Hash, Length = old.Length, Time = old.Time };
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            // Our last copy of it is missing or damaged, so read the save itself.
            if (File.Exists(target))
                File.Delete(target);
        }

        string source = System.IO.Path.Combine(saves, entry.Path);
        options.Between?.Invoke(entry.Path);
        string hash;
        using (FileStream from = new(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan))
        {
            if (from.Length != entry.Length)
                throw new Changed($"{entry.Path} changed size");
            if (from.Length <= WholeInMemory)
            {
                // Short files are read in one go and let go of at once, so the game never finds a save held open for long.
                byte[] all = new byte[from.Length];
                int got = 0;
                while (got < all.Length)
                {
                    int n = from.Read(all, got, all.Length - got);
                    if (n <= 0)
                        throw new Changed($"{entry.Path} got shorter");
                    got += n;
                }
                if (from.ReadByte() != -1)
                    throw new Changed($"{entry.Path} got longer");
                from.Dispose();
                hash = Hex(Mix(Seed, all, all.Length));
                using FileStream to = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                to.Write(all, 0, all.Length);
                to.Flush(true);
            }
            else
            {
                using FileStream to = new(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
                byte[] part = new byte[1 << 20];
                long total = 0;
                ulong sum = Seed;
                int n;
                while ((n = from.Read(part, 0, part.Length)) > 0)
                {
                    sum = Mix(sum, part, n);
                    to.Write(part, 0, n);
                    total += n;
                }
                to.Flush(true);
                if (total != entry.Length)
                    throw new Changed($"{entry.Path} changed size");
                hash = Hex(sum);
            }
        }
        options.Between?.Invoke(entry.Path);

        FileInfo still = new(source);
        if (!still.Exists || still.Length != entry.Length || still.LastWriteTimeUtc.Ticks != entry.Time)
            throw new Changed($"{entry.Path} was written while it was copied");
        if (HashOf(target, out long written) != hash || written != entry.Length)
            throw new IOException($"the copy of {entry.Path} doesn't match the save");
        try { File.SetLastWriteTimeUtc(target, new DateTime(entry.Time, DateTimeKind.Utc)); } catch { }
        return new Entry { Path = entry.Path, Hash = hash, Length = entry.Length, Time = entry.Time };
    }

    private static string HashOf(string file, out long length)
    {
        using FileStream from = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        byte[] part = new byte[1 << 20];
        ulong sum = Seed;
        length = 0;
        int n;
        while ((n = from.Read(part, 0, part.Length)) > 0)
        {
            sum = Mix(sum, part, n);
            length += n;
        }
        return Hex(sum);
    }

    // A checksum of our own (64-bit FNV-1a): the loader's .NET 6 and the .NET 8 we build with keep the
    // built-in ones in different files. It guards against damaged or cut off files, which is all it's for.
    private const ulong Seed = 14695981039346656037UL;

    private static ulong Mix(ulong sum, byte[] bytes, int count)
    {
        unchecked
        {
            for (int i = 0; i < count; i++)
                sum = (sum ^ bytes[i]) * 1099511628211UL;
        }
        return sum;
    }

    private static string Hex(ulong sum) => sum.ToString("X16", CultureInfo.InvariantCulture);

    // ---------- listing ----------

    /// <summary>Every file below a folder with its size and time of last writing, in a fixed order.</summary>
    public static List<Entry> List(string folder)
    {
        List<Entry> all = new();
        foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
            all.Add(new Entry
            {
                Path = System.IO.Path.GetRelativePath(folder, file.FullName),
                Length = file.Length,
                Time = file.LastWriteTimeUtc.Ticks,
            });
        all.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
        return all;
    }

    private static bool Same(List<Entry> now, Dictionary<string, Entry> then)
    {
        if (now.Count != then.Count)
            return false;
        foreach (Entry entry in now)
            if (!then.TryGetValue(entry.Path, out Entry old) || old.Length != entry.Length || old.Time != entry.Time)
                return false;
        return true;
    }

    private static void WriteList(string folder, string saves, List<Entry> entries, DateTime now)
    {
        StringBuilder text = new();
        text.AppendLine("Save Snapshots: list of this copy. Don't change this file; without it the copy doesn't count.");
        text.AppendLine($"taken\t{now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        text.AppendLine($"from\t{saves}");
        text.AppendLine($"size\t{entries.Sum(e => e.Length)}");
        foreach (Entry entry in entries)
            text.AppendLine($"file\t{entry.Hash}\t{entry.Length}\t{entry.Time}\t{entry.Path}");
        text.AppendLine($"end\t{entries.Count}");
        string file = System.IO.Path.Combine(folder, ListName);
        using FileStream to = new(file, FileMode.Create, FileAccess.Write, FileShare.None);
        byte[] bytes = new UTF8Encoding(false).GetBytes(text.ToString());
        to.Write(bytes, 0, bytes.Length);
        to.Flush(true);
    }

    /// <summary>The list of a copy, or null when the list is missing or cut short. Such a folder isn't a copy.</summary>
    private static Dictionary<string, Entry> Read(string folder)
    {
        try
        {
            string file = System.IO.Path.Combine(folder, ListName);
            if (!File.Exists(file))
                return null;
            Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
            int end = -1;
            foreach (string line in File.ReadAllLines(file))
            {
                string[] parts = line.Split('\t');
                if (parts[0] == "file" && parts.Length == 5 && end < 0)
                    entries[parts[4]] = new Entry
                    {
                        Hash = parts[1],
                        Length = long.Parse(parts[2], CultureInfo.InvariantCulture),
                        Time = long.Parse(parts[3], CultureInfo.InvariantCulture),
                        Path = parts[4],
                    };
                else if (parts[0] == "end" && parts.Length == 2)
                    end = int.Parse(parts[1], CultureInfo.InvariantCulture);
            }
            return end == entries.Count && end > 0 ? entries : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsStamp(string name) =>
        DateTime.TryParseExact(name, Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>The finished copies, oldest first. Folders we didn't make, or that lost their list, are left out and left alone.</summary>
    private static List<Copy> Copies(string root)
    {
        List<Copy> copies = new();
        if (!Directory.Exists(root))
            return copies;
        foreach (string folder in Directory.GetDirectories(root))
        {
            string name = System.IO.Path.GetFileName(folder);
            if (!DateTime.TryParseExact(name, Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime taken))
                continue;
            Dictionary<string, Entry> entries = Read(folder);
            if (entries != null)
                copies.Add(new Copy { Folder = folder, Name = name, Taken = taken, Entries = entries });
        }
        copies.Sort((a, b) => a.Taken.CompareTo(b.Taken));
        return copies;
    }

    // ---------- old copies ----------

    /// <summary>
    /// Keeps the newest copies, and for the last days with a copy the first one of each day: that one was taken
    /// before the day's play, so a day of crashes and restarts can't push out the state from before it.
    /// </summary>
    private static int Thin(string root, Options options, out int kept)
    {
        List<Copy> copies = Copies(root);
        HashSet<string> stay = new(StringComparer.OrdinalIgnoreCase);
        foreach (Copy copy in copies.Skip(Math.Max(0, copies.Count - Math.Max(3, options.Keep))))
            stay.Add(copy.Folder);
        foreach (IGrouping<DateTime, Copy> day in copies.GroupBy(c => c.Taken.Date).OrderByDescending(g => g.Key).Take(Math.Max(0, options.Days)))
            stay.Add(day.First().Folder);
        int removed = 0;
        foreach (Copy copy in copies)
        {
            if (stay.Contains(copy.Folder))
                continue;
            try
            {
                // Without its list first, so a half removed folder never passes for a copy.
                string gone = copy.Folder + Unfinished;
                Directory.Move(copy.Folder, gone);
                Remove(gone);
                removed++;
            }
            catch { }
        }
        kept = copies.Count - removed;
        return removed;
    }

    private static void Remove(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
            File.Delete(file);
        }
        Directory.Delete(folder, true);
    }

    // ---------- small things ----------

    private static string Full(string path) =>
        System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);

    /// <summary>True when the first folder is the second one or lies inside it.</summary>
    private static bool Inside(string folder, string other)
    {
        string a = folder + System.IO.Path.DirectorySeparatorChar, b = other + System.IO.Path.DirectorySeparatorChar;
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase);
    }

    private static long Free(string root)
    {
        try { return new DriveInfo(System.IO.Path.GetPathRoot(root)!).AvailableFreeSpace; }
        catch { return -1; }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newName, string existingName, IntPtr security);

    private static bool WindowsLink(string newName, string existing) => CreateHardLink(newName, existing, IntPtr.Zero);

    private static void WriteNote(string root, string saves)
    {
        string name = System.IO.Path.GetFileName(saves);
        string text =
            "SAVE SNAPSHOTS - how to go back to an older copy of your saves\r\n" +
            "\r\n" +
            "Each folder here is one full copy of your Long Dark saves. Its name is the date and time the game\r\n" +
            "was started, so it holds your saves as they were BEFORE that play session.\r\n" +
            "A new folder appears only when the saves changed since the last copy.\r\n" +
            "\r\n" +
            "To go back:\r\n" +
            "1. Close the game.\r\n" +
            "2. Open the folder that holds your saves (press Win+R, paste this, Enter):\r\n" +
            $"       {System.IO.Path.GetDirectoryName(saves)}\r\n" +
            $"3. In there, rename the folder \"{name}\" to \"{name} broken\". Nothing is lost that way.\r\n" +
            "4. Open the dated folder you want here, and COPY (don't move) the folder\r\n" +
            $"   \"{name}\" from inside it to the place from step 2.\r\n" +
            "5. Start the game. If Steam says the cloud saves differ, pick the files on this PC.\r\n" +
            $"6. When all is well, you can delete \"{name} broken\".\r\n" +
            "\r\n" +
            "Good to know:\r\n" +
            "- The mod never restores by itself and never writes to your saves. It only reads them.\r\n" +
            "- Always copy out of a dated folder, never move, and don't edit files in it: unchanged saves\r\n" +
            "  share their disk space between the dated folders, so an edit would show up in all of them.\r\n" +
            "- Kept: the newest copies, plus the first copy of each of the last days you played. Older ones\r\n" +
            "  are removed by the mod. To keep one for good, copy that folder to another place.\r\n" +
            "- backup.txt in each folder is the mod's checklist of that copy. Leave it there.\r\n" +
            "- Settings: UserData\\MelonPreferences.cfg in the game folder, section [SaveSnapshots],\r\n" +
            "  or the Mods page in the game's Options if you have it.\r\n";
        string file = System.IO.Path.Combine(root, NoteName);
        try
        {
            if (!File.Exists(file) || File.ReadAllText(file) != text)
                File.WriteAllText(file, text, new UTF8Encoding(false));
        }
        catch { }
    }
}
