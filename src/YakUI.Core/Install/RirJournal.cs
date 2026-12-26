using System.Globalization;
using YakUI.Core.Localization;

namespace YakUI.Core.Install;

/// <summary>Запись журнала RIR_PluginManager (FR-57b): файл отключён на время сеанса Revit переименованием в <c>.off</c>.</summary>
public sealed record RirEntry(string Path, string? RevitYear, int Pid, DateTimeOffset? ProcessStart, string? Computer, DateTimeOffset? WrittenAt)
{
    /// <summary>Файл на диске: путь из журнала с дописанным <c>.off</c>.</summary>
    public string OffPath => Path + RirJournal.OffSuffix;
}

/// <summary>
/// Журнал RIR_PluginManager <c>%APPDATA%\Autodesk\Revit\Addins\RIR_PluginManager\disabled-plugins.txt</c> (FR-57b): строка —
/// поля через TAB: путь без <c>.off</c>, год Revit (<c>?</c> — неизвестен), PID, время запуска процесса (ISO 8601, UTC),
/// компьютер, время записи; <c>#</c> — комментарий. Только чтение, без блокировки; файла может не быть.
/// </summary>
public sealed class RirJournal
{
    public const string OffSuffix = ".off";

    /// <summary>Мьютекс, который берут RIR и <c>restore.ps1</c> на время своих изменений.</summary>
    public const string MutexName = @"Local\RIR_PluginManager.DisabledPlugins";

    private readonly Dictionary<string, RirEntry> _byPath;

    public RirJournal(IReadOnlyList<RirEntry> entries)
    {
        Entries = entries;
        _byPath = new Dictionary<string, RirEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in entries)
            _byPath[Normalize(e.Path)] = e;
    }

    public static RirJournal Empty { get; } = new([]);

    public IReadOnlyList<RirEntry> Entries { get; }

    public static string DefaultPath(string appData) =>
        System.IO.Path.Combine(appData, "Autodesk", "Revit", "Addins", "RIR_PluginManager", "disabled-plugins.txt");

    public static RirJournal Read(string path)
    {
        try
        {
            if (!File.Exists(path))
                return Empty;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return Parse(reader.ReadToEnd());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }

    public static RirJournal Parse(string text)
    {
        var entries = new List<RirEntry>();
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.TrimStart('﻿');
            if (line.TrimStart().StartsWith('#') || line.Trim().Length == 0)
                continue;
            var f = line.Split('\t');
            if (f.Length < 3 || f[0].Trim().Length == 0 || !int.TryParse(f[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
                continue;
            entries.Add(new RirEntry(
                f[0].Trim(),
                f[1].Trim() is { Length: > 0 } y && y != "?" ? y : null,
                pid,
                f.Length > 3 ? Time(f[3]) : null,
                f.Length > 4 && f[4].Trim().Length > 0 ? f[4].Trim() : null,
                f.Length > 5 ? Time(f[5]) : null));
        }

        return new RirJournal(entries);
    }

    private static DateTimeOffset? Time(string s) =>
        DateTimeOffset.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t : null;

    private static string Normalize(string p)
    {
        try
        {
            return System.IO.Path.GetFullPath(p).TrimEnd('\\');
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return p;
        }
    }

    /// <summary>Запись для файла на диске (<c>X.gha.off</c>) или пути без <c>.off</c>; null — чужой <c>.off</c>, не трогать.</summary>
    public RirEntry? For(string path)
    {
        var p = path.EndsWith(OffSuffix, StringComparison.OrdinalIgnoreCase) ? path[..^OffSuffix.Length] : path;
        return _byPath.TryGetValue(Normalize(p), out var e) ? e : null;
    }

    /// <summary>Записи внутри папки (или сам файл).</summary>
    public IReadOnlyList<RirEntry> Under(string pathOrFolder)
    {
        var root = Normalize(pathOrFolder);
        return Entries.Where(e =>
        {
            var p = Normalize(e.Path);
            return p.Equals(root, StringComparison.OrdinalIgnoreCase) || p.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        }).ToList();
    }

    /// <summary>«disabled · Revit 2025» — тег места (FR-55c); год неизвестен — без года.</summary>
    public static string Tag(RirEntry e) => e.RevitYear is { } y ? "disabled · Revit " + y : "disabled · Revit";

    /// <summary>Причина запрета изменений: «отключён открытым Revit 2025».</summary>
    public static string BlockedReason(RirEntry e) => e.RevitYear is { } y
        ? L.T("Rir.Blocked", $"отключён открытым Revit {y}")
        : L.T("Rir.BlockedNoYear", $"отключён открытым Revit");
}
