using Microsoft.Data.Sqlite;
using YakUI.Core.Storage;

namespace YakUI.Core.Install;

/// <summary>Хранилище результатов разбора файлов (0.4.12): ключ — путь, вид разбора, размер и дата изменения.</summary>
public interface IFileParseStore
{
    string? Get(string path, string kind, long size, long mtime);

    void Put(string path, string kind, long size, long mtime, string value);

    /// <summary>Записать накопленное одной транзакцией.</summary>
    void Flush();
}

/// <summary>
/// Кэш разбора файлов плагинов: BaseID и импорты Python у <c>.ghuser</c>, GUID компонентов, вкладки и Id у <c>.gha</c>.
/// Файл перечитывается только если изменились размер или дата; результат держится в памяти и (если задано
/// <see cref="Store"/>) в базе YakUI — после перезапуска разбор не повторяется.
/// </summary>
public static class FileParseCache
{
    private static readonly Dictionary<(string Path, string Kind), (long Size, long MTime, string Value)> Memory = new();

    /// <summary>Постоянное хранилище; null — только память (тесты, CLI).</summary>
    public static IFileParseStore? Store { get; set; }

    private static long _hits;
    private static long _misses;

    /// <summary>Сколько разборов взято из кэша и сколько выполнено (для замеров в журнале).</summary>
    public static (long Hits, long Misses) Stats => (Interlocked.Read(ref _hits), Interlocked.Read(ref _misses));

    public static void ResetStats()
    {
        Interlocked.Exchange(ref _hits, 0);
        Interlocked.Exchange(ref _misses, 0);
    }

    private static readonly AsyncLocal<CancellationToken> Current = new();

    /// <summary>0.4.17: отмена текущего скана — проверяется перед разбором каждого файла (первый скан без кэша идёт секунды).</summary>
    public static CancellationToken Cancellation
    {
        get => Current.Value;
        set => Current.Value = value;
    }

    public static string Get(string path, string kind, Func<string, string> parse)
    {
        Cancellation.ThrowIfCancellationRequested();
        long size, mtime;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists)
                return parse(path);
            size = fi.Length;
            mtime = fi.LastWriteTimeUtc.Ticks;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return parse(path);
        }

        var key = (path.ToUpperInvariant(), kind);
        lock (Memory)
        {
            if (Memory.TryGetValue(key, out var m) && m.Size == size && m.MTime == mtime)
            {
                Interlocked.Increment(ref _hits);
                return m.Value;
            }
        }

        string? value = null;
        try
        {
            value = Store?.Get(path, kind, size, mtime);
        }
        catch (Exception e) when (e is SqliteException or InvalidOperationException)
        {
            // база недоступна — разобрать заново
        }

        if (value is not null)
        {
            Interlocked.Increment(ref _hits);
        }
        else
        {
            Interlocked.Increment(ref _misses);
            value = parse(path);
            try
            {
                Store?.Put(path, kind, size, mtime, value);
            }
            catch (Exception e) when (e is SqliteException or InvalidOperationException)
            {
                // не записали — останется в памяти
            }
        }

        lock (Memory)
            Memory[key] = (size, mtime, value);
        return value;
    }

    /// <summary>Записать накопленные результаты в базу (в конце сканирования).</summary>
    public static void Flush()
    {
        try
        {
            Store?.Flush();
        }
        catch (Exception e) when (e is SqliteException or InvalidOperationException)
        {
            // не записали — останется в памяти до следующего раза
        }
    }

    /// <summary>Набор строк (по одной в строке).</summary>
    public static IReadOnlySet<string> GetSet(string path, string kind, Func<string, IEnumerable<string>> parse, StringComparer? comparer = null) =>
        Get(path, kind, p => string.Join('\n', parse(p))).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(comparer ?? StringComparer.Ordinal);
}

/// <summary>Кэш разбора в SQLite (таблица <c>file_parse_cache</c>).</summary>
public sealed class SqliteFileParseStore(YakUiDatabase db) : IFileParseStore
{
    private Dictionary<(string Path, string Kind), (long Size, long MTime, string Value)>? _all;

    /// <summary>Весь кэш читается из базы один раз (одним запросом), дальше — из памяти: база не нужна на каждый файл.</summary>
    public string? Get(string path, string kind, long size, long mtime)
    {
        var all = _all;
        if (all is null)
        {
            all = db.WithConnection(c =>
            {
                var d = new Dictionary<(string, string), (long, long, string)>();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT path, kind, size, mtime, value FROM file_parse_cache;";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    d[(r.GetString(0).ToUpperInvariant(), r.GetString(1))] = (r.GetInt64(2), r.GetInt64(3), r.GetString(4));
                return d;
            });
            lock (this)
                _all ??= all;
            all = _all;
        }

        lock (this)
            return all.TryGetValue((path.ToUpperInvariant(), kind), out var v) && v.Size == size && v.MTime == mtime ? v.Value : null;
    }

    private readonly List<(string Path, string Kind, long Size, long MTime, string Value)> _pending = [];

    /// <summary>Запись копится и уходит пачкой (по 500 или при <see cref="Flush"/>): тысячи объектов — одна транзакция.</summary>
    public void Put(string path, string kind, long size, long mtime, string value)
    {
        bool full;
        lock (_pending)
        {
            _pending.Add((path, kind, size, mtime, value));
            full = _pending.Count >= 500;
        }

        if (full)
            Flush();
    }

    public void Flush()
    {
        List<(string Path, string Kind, long Size, long MTime, string Value)> batch;
        lock (_pending)
        {
            if (_pending.Count == 0)
                return;
            batch = [.. _pending];
            _pending.Clear();
        }

        db.WithConnection(c =>
        {
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO file_parse_cache (path, kind, size, mtime, value) VALUES ($p, $k, $s, $m, $v);";
            var p = cmd.Parameters.Add("$p", SqliteType.Text);
            var k = cmd.Parameters.Add("$k", SqliteType.Text);
            var sz = cmd.Parameters.Add("$s", SqliteType.Integer);
            var m = cmd.Parameters.Add("$m", SqliteType.Integer);
            var v = cmd.Parameters.Add("$v", SqliteType.Text);
            foreach (var r in batch)
            {
                (p.Value, k.Value, sz.Value, m.Value, v.Value) = (r.Path, r.Kind, r.Size, r.MTime, r.Value);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        });
    }
}
