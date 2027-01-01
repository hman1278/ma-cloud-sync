namespace MACloudSync.Core;

/// <param name="Path">Cloud path, e.g. "MA3/Macros/Festival" or "Other".</param>
public record CloudFolder(string Path, string Name, int Count, long Size, DateTime Modified);

/// <summary>Turns the flat list of cloud files into folders to browse. The top level shows the kinds, without the "MA3" above them.</summary>
public static class CloudFolders
{
    public static (List<CloudFolder> Folders, List<CloudFile> Files) In(IEnumerable<CloudFile> all, string folder)
    {
        var files = new List<CloudFile>();
        var folders = new Dictionary<string, List<CloudFile>>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Below(all, folder))
        {
            var start = folder != "" ? folder.Length + 1 : f.Path.StartsWith("MA3/") ? 4 : 0;
            var end = f.Path.IndexOf('/', start);
            if (end < 0) { files.Add(f); continue; }
            if (!folders.TryGetValue(f.Path[..end], out var list)) folders[f.Path[..end]] = list = [];
            list.Add(f);
        }
        return (folders.Select(x => new CloudFolder(x.Key, folder == "" ? Ma3Layout.Label(x.Key.Split('/')[^1]) : x.Key.Split('/')[^1],
                x.Value.Count, x.Value.Sum(f => f.Size), x.Value.Max(f => f.Modified))).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            files.OrderByDescending(f => f.Modified).ToList());
    }

    public static IEnumerable<CloudFile> Below(IEnumerable<CloudFile> all, string folder) =>
        folder == "" ? all : all.Where(f => f.Path.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase));

    public static string Parent(string folder) => folder.LastIndexOf('/') is > 3 and var i ? folder[..i] : "";

    /// <summary>What to save for a selection of folders and files. Folders keep everything inside them in place.</summary>
    public static List<(CloudFile File, string Name)> ToSave(IReadOnlyCollection<CloudFile> all, IEnumerable<string> folders, IEnumerable<CloudFile> files)
    {
        var result = new List<(CloudFile, string)>();
        var (seen, names) = (new HashSet<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        foreach (var folder in folders)
            foreach (var f in Below(all, folder))
                if (seen.Add(f.Path)) { var n = f.Path[(folder.LastIndexOf('/') + 1)..]; names.Add(n); result.Add((f, n)); }
        foreach (var f in files)
            if (seen.Add(f.Path)) // search results from different folders can have the same name
            { var n = names.Add(f.Name) ? f.Name : f.Path[(f.Path.IndexOf('/') + 1)..]; names.Add(n); result.Add((f, n)); }
        return result;
    }
}
