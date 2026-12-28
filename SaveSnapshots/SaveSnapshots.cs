using System;
using System.IO;
using System.Reflection;
using System.Threading;
using MelonLoader;
using MelonLoader.Utils;

[assembly: AssemblyTitle("SaveSnapshots")]
[assembly: AssemblyVersion("1.1.1")]
[assembly: AssemblyFileVersion("1.1.1")]
[assembly: MelonInfo(typeof(SaveSnapshots.SaveSnapshotsMod), "Save Snapshots", "1.1.1", "Sondredd")]
[assembly: MelonGame("Hinterland", "TheLongDark")]

namespace SaveSnapshots;

/// <summary>
/// Each time the game starts, the saves are copied to a dated folder outside the save folder, before the game or
/// another mod has done anything with them. The copy is checked; when the saves didn't change since the last
/// copy, none is made. Going back to a copy is done by hand, see "How to restore.txt" in the backup folder.
/// The mod only reads the save folder. It never writes, moves or deletes anything in it.
/// It was called Save Backup (SaveBackup.dll) until 1.0.0; another author's mod has that name.
/// </summary>
public sealed class SaveSnapshotsMod : MelonMod
{
    /// <summary>What the last run did. The Reports mod shows static fields, so this lands in every report.</summary>
    public static string State = "not run yet";
    public static string SaveFolder = "", BackupFolder = "";

    private static volatile Backup.Result finished;

    public override void OnInitializeMelon()
    {
        MelonPreferences_Category category = MelonPreferences.CreateCategory("SaveSnapshots", "Save Snapshots");
        MelonPreferences_Entry<bool> on = category.CreateEntry("On", true, "Copy saves at game start",
            "Copies your saves to a dated folder each time the game starts. It only reads them.");
        MelonPreferences_Entry<string> folder = category.CreateEntry("Folder", "", "Backup folder",
            "Where the copies go. Empty means the folder \"Save backups\" in the game folder. Change it in the settings file.");
        MelonPreferences_Entry<int> keep = category.CreateEntry("Keep", 10, "Newest copies kept",
            "This many of the newest copies always stay, 3 to 50.");
        MelonPreferences_Entry<int> days = category.CreateEntry("Days", 14, "Days kept",
            "The first copy of each of the last days you played stays too, 0 to 60 days.");
        if (!on.Value)
        {
            State = "switched off";
            LoggerInstance.Msg("Switched off in the settings. No copy of the saves is made.");
            return;
        }
        if (OldOneLoaded())
        {
            State = "left to the old SaveBackup.dll";
            LoggerInstance.Warning("The older file of this mod, SaveBackup.dll, is still in the Mods folder and makes the copies this time. Delete it; this mod takes over then.");
            return;
        }

        SaveFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hinterland", "TheLongDark");
        BackupFolder = FindRoot(folder.Value);
        Backup.Options options = new() { Keep = Math.Clamp(keep.Value, 3, 50), Days = Math.Clamp(days.Value, 0, 60) };
        State = "copying";
        // Off the game's own thread, so the start isn't held up. Reading is all it does to the saves.
        Thread worker = new(() =>
        {
            try { finished = Backup.Run(SaveFolder, BackupFolder, options); }
            catch (Exception ex) { finished = new Backup.Result { Outcome = Backup.Outcome.Failed, Text = $"No copy this time: {ex.Message}" }; }
        })
        { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "Save Snapshots" };
        worker.Start();
    }

    /// <summary>
    /// True while this mod's own first version is installed next to it. Two of them would write the same folder at
    /// the same moment. The mod of the same file name by another author is a different thing and doesn't count.
    /// </summary>
    private static bool OldOneLoaded()
    {
        try
        {
            foreach (MelonMod mod in RegisteredMelons)
                if (mod != null && IsOldOne(mod.GetType()))
                    return true;
        }
        catch { }
        return false;
    }

    /// <summary>Goes by the names inside the file: its main class, and a class only this mod's copying code has.</summary>
    internal static bool IsOldOne(Type mod) =>
        mod.FullName == "SaveBackup.SaveBackupMod" && mod.Assembly.GetType("SaveBackup.Backup+Options") != null;

    /// <summary>
    /// "Save backups" in the game folder. Where a folder "Claude outputs" lies up to four levels above the game,
    /// as on the PC this was made for, the copies go in there instead.
    /// </summary>
    private static string FindRoot(string asked)
    {
        if (!string.IsNullOrWhiteSpace(asked))
            return asked.Trim();
        try
        {
            DirectoryInfo at = new(MelonEnvironment.GameRootDirectory);
            for (int i = 0; at != null && i < 4; i++, at = at.Parent)
            {
                string shared = Path.Combine(at.FullName, "Claude outputs");
                if (Directory.Exists(shared))
                    return Path.Combine(shared, "Save backups");
            }
        }
        catch { }
        return Path.Combine(MelonEnvironment.GameRootDirectory, "Save backups");
    }

    public override void OnUpdate()
    {
        Backup.Result result = finished;
        if (result == null)
            return;
        finished = null;
        State = $"{result.Outcome}: {result.Text} ({result.Ms:0} ms)";
        if (result.Outcome == Backup.Outcome.Failed)
            LoggerInstance.Warning($"{result.Text} ({result.Ms:0} ms)");
        else
            LoggerInstance.Msg($"{result.Text} ({result.Ms:0} ms)");
    }
}
