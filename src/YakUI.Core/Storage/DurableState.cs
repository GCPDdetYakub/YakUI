using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace YakUI.Core.Storage;

/// <summary>
/// Копия таблиц, которые нельзя потерять при карантине базы (NFR-05, 21.7), в JSON вне базы:
/// <c>&lt;данные&gt;\state\&lt;таблица&gt;.json</c>. Пишется после каждого изменения таблицы; при открытии базы
/// пустая таблица заполняется из копии (новая база после карантина или удаления файла).
/// Кэш каталога, инспекции и журнал сюда не входят — они восстанавливаются с сервера или не критичны.
/// </summary>
public sealed class DurableState
{
    /// <summary>Реестр установок (FR-46), закрепления (FR-55), отложенные удаления, скачанные yak (FR-17), реестр загрузок.</summary>
    public static IReadOnlyList<string> Tables { get; } = ["installs", "pins", "pending_removals", "yak_downloads", "downloads"];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly YakUiDatabase _db;

    public DurableState(YakUiDatabase db, string directory)
    {
        _db = db;
        Directory = directory;
    }

    public string Directory { get; }

    /// <summary>
    /// Подключить копию к открытой базе: пустые таблицы заполняются из <c>&lt;данные&gt;\state</c>, недостающие копии
    /// создаются. Возвращает восстановленные строки по таблицам.
    /// </summary>
    public static IReadOnlyDictionary<string, int> Attach(YakUiDatabase db, string dataDirectory)
    {
        var state = new DurableState(db, Path.Combine(dataDirectory, "state"));
        var restored = state.RestoreEmpty();
        state.SaveMissing();
        db.Durable = state;
        return restored;
    }

    private string FileOf(string table) => Path.Combine(Directory, table + ".json");

    /// <summary>Сохранить таблицу целиком (таблицы маленькие); запись атомарна — временный файл, затем замена.</summary>
    public void Save(string table)
    {
        if (!Tables.Contains(table))
            throw new ArgumentException($"Таблица {table} не входит в сохраняемые.", nameof(table));

        var rows = _db.WithConnection(c =>
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT * FROM {table};";
            using var r = cmd.ExecuteReader();
            var list = new List<Dictionary<string, object?>>();
            while (r.Read())
            {
                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                for (var i = 0; i < r.FieldCount; i++)
                    row[r.GetName(i)] = r.IsDBNull(i) ? null : r.GetValue(i);
                list.Add(row);
            }

            return list;
        });

        System.IO.Directory.CreateDirectory(Directory);
        var temp = FileOf(table) + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(rows, Json));
        File.Move(temp, FileOf(table), overwrite: true);
    }

    /// <summary>Первое использование: сохранить таблицы, для которых копии ещё нет.</summary>
    public void SaveMissing()
    {
        foreach (var table in Tables)
        {
            if (!File.Exists(FileOf(table)))
                Save(table);
        }
    }

    /// <summary>Заполнить пустые таблицы из копий; возвращает, сколько строк восстановлено по таблицам.</summary>
    public IReadOnlyDictionary<string, int> RestoreEmpty()
    {
        var restored = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var table in Tables)
        {
            var file = FileOf(table);
            if (!File.Exists(file))
                continue;

            List<Dictionary<string, JsonElement>>? rows;
            try
            {
                rows = JsonSerializer.Deserialize<List<Dictionary<string, JsonElement>>>(File.ReadAllText(file));
            }
            catch (JsonException)
            {
                continue; // испорченная копия не мешает работе
            }

            if (rows is null || rows.Count == 0)
                continue;

            var count = _db.WithConnection(c =>
            {
                using (var check = c.CreateCommand())
                {
                    check.CommandText = $"SELECT COUNT(*) FROM {table};";
                    if ((long)check.ExecuteScalar()! > 0)
                        return 0;
                }

                var columns = Columns(c, table);
                using var tx = c.BeginTransaction();
                var n = 0;
                foreach (var row in rows)
                {
                    var names = row.Keys.Where(columns.Contains).ToList();
                    if (names.Count == 0)
                        continue;
                    using var cmd = c.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = $"INSERT OR IGNORE INTO {table} ({string.Join(", ", names)}) VALUES ({string.Join(", ", names.Select((_, i) => "$p" + i))});";
                    for (var i = 0; i < names.Count; i++)
                        cmd.Parameters.AddWithValue("$p" + i, Value(row[names[i]]));
                    n += cmd.ExecuteNonQuery();
                }

                tx.Commit();
                return n;
            });

            if (count > 0)
                restored[table] = count;
        }

        return restored;
    }

    private static HashSet<string> Columns(SqliteConnection c, string table)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table});";
        using var r = cmd.ExecuteReader();
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (r.Read())
            set.Add(r.GetString(1));
        return set;
    }

    private static object Value(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => DBNull.Value,
        JsonValueKind.Number when e.TryGetInt64(out var l) => l,
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.True => 1L,
        JsonValueKind.False => 0L,
        _ => e.GetString() ?? (object)DBNull.Value,
    };
}
