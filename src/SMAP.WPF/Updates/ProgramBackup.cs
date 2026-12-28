using System.IO;
using System.Text.Json;

namespace SMAP_WPF.Updates;

// Shared by the installer, update worker and settings. Pending recovery is never a deletion target.
public static class ProgramBackup
{
    const string Inventory = ".smap-backup-files.json";
    static string Folder(string root) => Path.Combine(Path.GetFullPath(root), ".smap-backup");
    public static bool Exists(string root) => File.Exists(Path.Combine(Folder(root), Inventory));

    static void CheckPath(string path)
    {
        for (string? p = Path.GetFullPath(path); p != null; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Backup path contains a link.");
    }

    static IEnumerable<string> Files(string folder, List<string>? directories = null)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(folder))
        {
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Backup contains a link.");
            if (attributes.HasFlag(FileAttributes.Directory))
            {
                foreach (var file in Files(path, directories)) yield return file;
                directories?.Add(path);
            }
            else yield return path;
        }
    }

    // Caller holds the installation update lock. Rename on the same volume without copying the program.
    public static void Retain(string root, string source, IEnumerable<string> files)
    {
        CheckPath(source);
        var expected = files.Select(f => Path.GetRelativePath(source, f)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!expected.SetEquals(Files(source).Select(f => Path.GetRelativePath(source, f))))
            throw new IOException("Unexpected recovery contents.");
        string marker = Path.Combine(source, Inventory);
        using (var stream = new FileStream(marker, FileMode.CreateNew)) JsonSerializer.Serialize(stream, expected);
        try
        {
            Remove(root);
            Directory.Move(source, Folder(root));
        }
        catch { File.Delete(marker); throw; }
    }

    public static void Delete(string root)
    {
        string gate = Path.Combine(root, ".smap-update.lock");
        CheckPath(gate);
        using var updateLock = new FileStream(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Remove(root);
    }

    static void Remove(string root)
    {
        string folder = Folder(root);
        CheckPath(folder);
        if (!Directory.Exists(folder)) return;
        string marker = Path.Combine(folder, Inventory);
        CheckPath(marker);
        if (!File.Exists(marker) || new FileInfo(marker).Length > 16 * 1024 * 1024)
            throw new IOException("Unrecognized backup.");
        var names = JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(marker)) ?? throw new InvalidDataException();
        var expected = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var directories = new List<string>();
        var files = Files(folder, directories).Where(f => f != marker).ToArray();
        if (files.Any(f => !expected.Contains(Path.GetRelativePath(folder, f))))
            throw new IOException("Unrecognized file in backup.");
        foreach (var file in files) File.Delete(file);
        foreach (var directory in directories) Directory.Delete(directory);
        File.Delete(marker);
        Directory.Delete(folder);
    }
}
