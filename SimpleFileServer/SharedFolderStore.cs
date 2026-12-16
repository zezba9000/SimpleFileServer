using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SimpleFileServer;

internal sealed class SharedFolderStore(string directory)
{
    public static SharedFolderStore CurrentUser { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "SimpleFileServer"));

    private readonly string _file = Path.Combine(directory, "shares.json");

    public SharedRoot[] Load()
    {
        if (!File.Exists(_file)) return [];

        var roots = JsonSerializer.Deserialize<SharedRoot[]>(File.ReadAllBytes(_file))
            ?? throw new InvalidDataException("Expected a list of shared folders.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        // Removable drives may be offline. FileServer checks availability when sharing starts.
        foreach (var root in roots)
        {
            if (root?.Name == null || !SharedRoot.IsShareableName(root.Name) || !names.Add(root.Name) ||
                string.IsNullOrEmpty(root.FullPath) || !Path.IsPathFullyQualified(root.FullPath) ||
                !paths.Add(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root.FullPath))))
                throw new InvalidDataException("Invalid or duplicate entry in shares.json.");
        }
        return roots;
    }

    public void Save(IEnumerable<SharedRoot> roots)
    {
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(roots));
            File.Move(temporary, _file, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
