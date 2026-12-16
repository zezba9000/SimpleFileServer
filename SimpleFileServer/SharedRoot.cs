using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SimpleFileServer;

internal sealed record SharedRoot(string Name, string FullPath)
{
    public static SharedRoot? Create(string path, IEnumerable<SharedRoot> existing)
    {
        var directory = new DirectoryInfo(path);
        string fullPath = Path.TrimEndingDirectorySeparator(directory.FullName);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (existing.Any(root => root.FullPath.Equals(fullPath, comparison)))
            return null;

        string name = directory.Name;
        if (!IsShareableName(name))
            name = "Root";

        string alias = name;
        for (int i = 2; existing.Any(root => root.Name.Equals(alias, StringComparison.OrdinalIgnoreCase)); i++)
            alias = $"{name} ({i})";

        var root = new SharedRoot(alias, fullPath);
        root.Open();
        return root;
    }

    public DirectoryInfo Open()
    {
        var directory = new DirectoryInfo(FullPath);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new DirectoryNotFoundException($"Cannot share '{Name}'. Select an accessible folder, not a link.");
        return directory;
    }

    // Resolve only names that the browser and ZIP writer can also see. Never combine
    // a client-provided path with a physical directory.
    public FileSystemInfo? Resolve(IEnumerable<string> segments)
    {
        FileSystemInfo? current = Open();
        foreach (var segment in segments)
        {
            if (current is not DirectoryInfo directory || !IsShareableName(segment))
                return null;
            current = Children(directory).FirstOrDefault(item => item.Name == segment);
        }
        return current;
    }

    public static IEnumerable<FileSystemInfo> Children(DirectoryInfo directory)
    {
        return directory.EnumerateFileSystemInfos()
            .Where(item => !item.Attributes.HasFlag(FileAttributes.ReparsePoint) && IsShareableName(item.Name));
    }

    internal static bool IsShareableName(string name) =>
        name is not ("" or "." or "..") && name.IndexOfAny(['/', '\\', ':']) < 0 && !name.Any(char.IsControl);
}
