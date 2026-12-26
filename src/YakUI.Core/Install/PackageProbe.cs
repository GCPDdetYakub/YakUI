using System.IO.Compression;

namespace YakUI.Core.Install;

/// <summary>0.4.19 (FR-57f): часть для Grasshopper 2 — <c>.rhp</c>, ссылающийся на сборку <c>Grasshopper2</c>.</summary>
public static class Gh2Part
{
    public const string Package = "Grasshopper2";

    /// <summary>Grasshopper 2 есть только для Rhino 8 и новее.</summary>
    public static bool IsSupported(int major) => major >= 8;

    public static bool IsRhp(string file) => file.EndsWith(".rhp", StringComparison.OrdinalIgnoreCase);

    public static bool IsOff(string file) => file.EndsWith(".rhp" + RirJournal.OffSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>По содержимому: ссылки сборки, без выполнения кода; итог — в кэше разбора файлов.</summary>
    public static bool Is(string file) => (IsRhp(file) || IsOff(file)) && FileParseCache.Get(file, "gh2.ref", p =>
    {
        try
        {
            using var s = File.OpenRead(p);
            return PluginRuntime.ReadBuild(s).IsGrasshopper2 ? "1" : "0";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "0";
        }
    }) == "1";

    /// <summary>Файлы части в папке версии (включённые и <c>.rhp.off</c>); у самого Grasshopper 2 — пусто.</summary>
    public static IReadOnlyList<string> In(string package, string? directory)
    {
        if (directory is null || package.Equals(Package, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(directory))
            return [];
        try
        {
            return Directory.EnumerateFiles(directory, "*.rhp*", SearchOption.AllDirectories).Where(Is).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Переименовать <c>.rhp</c> ↔ <c>.rhp.off</c>; возвращает новые имена.</summary>
    public static IReadOnlyList<string> Switch(IEnumerable<string> files, bool on)
    {
        var result = new List<string>();
        foreach (var f in files)
        {
            var to = on ? (IsOff(f) ? f[..^RirJournal.OffSuffix.Length] : f) : IsOff(f) ? f : f + RirJournal.OffSuffix;
            if (!to.Equals(f, StringComparison.OrdinalIgnoreCase))
                File.Move(f, to, overwrite: false);
            result.Add(to);
        }

        return result;
    }
}

/// <summary>Что внутри пакета до установки (0.4.19): GUID компонентов <c>.gha</c> и часть для Grasshopper 2.</summary>
public sealed record PackageProbe(IReadOnlySet<Guid> Components, bool HasGrasshopper2)
{
    private const long MaxAssembly = 64L * 1024 * 1024;

    /// <param name="source">Файл <c>.yak</c> или распакованная папка.</param>
    /// <param name="workDirectory">Куда временно извлекаются сборки; созданная внутри папка удаляется.</param>
    public static PackageProbe Read(string package, string source, string workDirectory)
    {
        if (Directory.Exists(source))
        {
            var files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).ToList();
            return new PackageProbe(ComponentsOf(files.Where(ThirdPartyPlugin.IsGha)),
                !package.Equals(Gh2Part.Package, StringComparison.OrdinalIgnoreCase) && files.Any(f => Gh2Part.IsRhp(f) && Gh2Part.Is(f)));
        }

        var temp = Path.Combine(workDirectory, "probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var zip = ZipFile.OpenRead(source);
            var gha = new List<string>();
            var gh2 = false;
            foreach (var e in zip.Entries.Where(e => e.Length is > 0 and <= MaxAssembly))
            {
                if (ThirdPartyPlugin.IsGha(e.Name))
                {
                    // Имя файла в архиве не используется — только порядковый номер (защита от zip-slip).
                    Directory.CreateDirectory(temp);
                    var to = Path.Combine(temp, gha.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".gha");
                    Copy(e, to);
                    gha.Add(to);
                }
                else if (!gh2)
                {
                    gh2 = IsGrasshopper2(e);
                }
            }

            return new PackageProbe(ComponentsOf(gha), gh2 && !package.Equals(Gh2Part.Package, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            BuiltInInstaller.DeleteQuietly(temp);
        }
    }

    /// <summary>0.4.22: только часть для Grasshopper 2 — все <c>.rhp</c> архива в любых подпапках.</summary>
    public static bool HasGrasshopper2In(string package, string yakFile)
    {
        if (package.Equals(Gh2Part.Package, StringComparison.OrdinalIgnoreCase))
            return false;
        using var zip = ZipFile.OpenRead(yakFile);
        return zip.Entries.Any(IsGrasshopper2);
    }

    private static bool IsGrasshopper2(ZipArchiveEntry e)
    {
        if (!Gh2Part.IsRhp(e.Name) || e.Length is 0 or > MaxAssembly)
            return false;
        using var memory = new MemoryStream();
        using (var s = e.Open())
            CopyLimited(s, memory);
        memory.Position = 0;
        return PluginRuntime.ReadBuild(memory).IsGrasshopper2;
    }

    public static IReadOnlySet<Guid> ComponentsOf(IEnumerable<string> gha) => gha.SelectMany(GhIdentity.ComponentGuids).ToHashSet();

    private static void Copy(ZipArchiveEntry entry, string to)
    {
        using var s = entry.Open();
        using var f = File.Create(to);
        CopyLimited(s, f);
    }

    /// <summary>Размер в заголовке архива может быть неверным — читается не больше лимита.</summary>
    private static void CopyLimited(Stream from, Stream to)
    {
        var buffer = new byte[81920];
        long total = 0;
        int n;
        while ((n = from.Read(buffer)) > 0)
        {
            if ((total += n) > MaxAssembly)
                throw new InvalidDataException("assembly size limit");
            to.Write(buffer, 0, n);
        }
    }
}

/// <summary>0.4.19 (FR-57g): установленный плагин с теми же компонентами, что у нового пакета.</summary>
public sealed record ComponentConflict(InstalledItem Item, int Common, int OldTotal)
{
    /// <summary>Отключить старый можно файлом <c>.no&lt;N&gt;</c>: он лежит в Libraries, а Rhino читает этот файл.</summary>
    public bool CanDisableOld => Item.SwitchFiles.Count > 0 && GhNoLoad.CanSwitch(Item.Target.Major);

    /// <summary>Плагины вне профиля пакетов этой версии Rhino, чьи GUID компонентов совпали; отключённые не считаются.</summary>
    public static IReadOnlyList<ComponentConflict> Find(IReadOnlySet<Guid> incoming, IReadOnlyList<InstalledItem> installed)
    {
        if (incoming.Count == 0)
            return [];
        var result = new List<ComponentConflict>();
        foreach (var i in installed.Where(i => i.Loose is not null || i.CustomRecord is { Mode: InstallMode.GhLibraries or InstallMode.Custom }))
        {
            var old = PackageProbe.ComponentsOf(InstalledItem.ActiveGhaOf(i));
            var common = old.Count(incoming.Contains);
            if (common > 0)
                result.Add(new ComponentConflict(i, common, old.Count));
        }

        return result;
    }
}
