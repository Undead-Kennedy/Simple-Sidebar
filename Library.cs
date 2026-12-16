using System.IO;
using Microsoft.VisualBasic.FileIO;

namespace SimpleSidebar;

/// <summary>Operações sobre a pasta raiz: a estrutura em disco é a fonte da verdade.</summary>
internal static class Library
{
    public static bool IsShortcut(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".url", StringComparison.OrdinalIgnoreCase);
    }

    static bool Visible(FileSystemInfo i) => (i.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0;

    public static List<Node> Load(string dir, Node? parent, HashSet<string> expanded)
    {
        var list = new List<Node>();
        try
        {
            var di = new DirectoryInfo(dir);

            foreach (var d in di.EnumerateDirectories().Where(Visible)
                         .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var n = new Node
                {
                    Name = d.Name, Path = d.FullName, IsFolder = true, Parent = parent,
                    Icon = IconLoader.Folder, IsExpanded = expanded.Contains(d.FullName),
                };
                foreach (var c in Load(d.FullName, n, expanded)) n.Children.Add(c);
                list.Add(n);
            }

            foreach (var f in di.EnumerateFiles().Where(Visible)
                         .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var name = Path.GetFileNameWithoutExtension(f.Name);
                list.Add(new Node
                {
                    Name = name.Length > 0 ? name : f.Name, Path = f.FullName, Parent = parent,
                    Icon = IconLoader.Get(f.FullName),
                });
            }
        }
        catch { /* pasta inacessível: mostra o que deu */ }
        return list;
    }

    public static string Unique(string dir, string name, string ext)
    {
        var p = Path.Combine(dir, name + ext);
        for (int i = 2; File.Exists(p) || Directory.Exists(p); i++)
            p = Path.Combine(dir, $"{name} ({i}){ext}");
        return p;
    }

    /// <summary>Move um arquivo/pasta para destDir. Retorna false se não houve mudança.</summary>
    public static bool MoveInto(string src, string destDir)
    {
        src = Path.GetFullPath(src).TrimEnd('\\');
        destDir = Path.GetFullPath(destDir).TrimEnd('\\');

        bool isDir = Directory.Exists(src);
        if (!isDir && !File.Exists(src)) return false;

        if (string.Equals(Path.GetDirectoryName(src), destDir, StringComparison.OrdinalIgnoreCase)) return false;
        if (isDir && (destDir + "\\").StartsWith(src + "\\", StringComparison.OrdinalIgnoreCase)) return false;

        Directory.CreateDirectory(destDir);
        if (isDir)
            Directory.Move(src, Unique(destDir, Path.GetFileName(src), ""));
        else
            File.Move(src, Unique(destDir, Path.GetFileNameWithoutExtension(src), Path.GetExtension(src)));
        return true;
    }

    /// <summary>Cria um .lnk apontando para target (usado para exe, arquivos e pastas soltos).</summary>
    public static void ShortcutInto(string target, string destDir)
    {
        target = target.TrimEnd('\\');
        var name = Path.GetFileNameWithoutExtension(target);
        if (name.Length == 0) name = Path.GetFileName(target);
        if (name.Length == 0) name = target.Replace(":", "");

        Directory.CreateDirectory(destDir);
        var lnk = Unique(destDir, name, ".lnk");

        var type = Type.GetTypeFromProgID("WScript.Shell")
                   ?? throw new InvalidOperationException("WScript.Shell indisponível.");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic sc = shell.CreateShortcut(lnk);
        sc.TargetPath = target;
        sc.WorkingDirectory = Directory.Exists(target) ? target : Path.GetDirectoryName(target) ?? "";
        sc.Save();
    }

    public static void CreateFolder(string parentDir, string name) =>
        Directory.CreateDirectory(Unique(parentDir, name, ""));

    public static void Rename(Node node, string newName)
    {
        var dir = Path.GetDirectoryName(node.Path)!;
        if (node.IsFolder)
            Directory.Move(node.Path, Path.Combine(dir, newName));
        else
            File.Move(node.Path, Path.Combine(dir, newName + Path.GetExtension(node.Path)));
    }

    public static void Delete(Node node)
    {
        if (node.IsFolder)
            FileSystem.DeleteDirectory(node.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        else
            FileSystem.DeleteFile(node.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
    }
}
