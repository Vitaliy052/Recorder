using System.Text.RegularExpressions;

namespace Recorder;

public static class Library
{
    public static string[] Folders(string root) => new DirectoryInfo(root).GetDirectories()
        .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
        .Select(d => d.Name).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();

    static void CheckName(string part)
    {
        if (string.IsNullOrWhiteSpace(part) || part.Length>255 || part.EndsWith('.') ||
            part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
            Regex.IsMatch(part.Split('.')[0].TrimEnd(), @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|(?:COM|LPT)[0-9¹²³])$",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
            throw new ArgumentException("Недопустимое или слишком длинное имя.");
    }

    static string DirectoryPath(string root,string folder)
    {
        if (folder=="") return root;
        CheckName(folder);
        var path = Path.Combine(root,folder);
        if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new DirectoryNotFoundException("Подпапка недоступна. Обновите список.");
        return path;
    }

    public static string Preview(string source,string root,string folder,string name)
    {
        source = Path.GetFullPath(source);
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var parent = Path.GetDirectoryName(source)!;
        var relative = Path.GetRelativePath(root,parent);
        if (relative!=".") DirectoryPath(root,relative);
        if (!File.Exists(source) || !source.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase) ||
            File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Исходное видео недоступно.");
        var dest = DirectoryPath(root,folder);
        while (name.EndsWith(".mp4",StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        CheckName(name);
        for (int n=1; ;n++)
        {
            var file = n==1 ? name+".mp4" : $"{name} ({n}).mp4";
            CheckName(file);
            var candidate = Path.Combine(dest,file);
            if (candidate.Equals(source,StringComparison.OrdinalIgnoreCase)) return source;
            if (!Path.Exists(candidate)) return candidate;
        }
    }

    public static string Move(string source,string root,string folder,string name)
    {
        var target = Preview(source,root,folder,name);
        if (target!=Path.GetFullPath(source)) File.Move(source,target,overwrite:false);
        return target;
    }
}
