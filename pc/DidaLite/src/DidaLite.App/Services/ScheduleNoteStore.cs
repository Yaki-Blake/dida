using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DidaLite.Core;
using DidaLite.Core.Models;
using DidaLite.Data.Sync;

namespace DidaLite.App.Services;

/// <summary>
/// 课表备注的存储核心：两层内容、一份文件、线程安全。
/// <para>
/// 路径由构造参数给出而不是写死 <c>DataPaths</c>，测试才能指向隔离目录，
/// 不去碰用户真实的 schedule_notes.json。生产代码走 <see cref="ScheduleNotes"/> 那个静态门面。
/// </para>
/// <para>
/// <b>键的语义就是同步协议里那一套</b>（见 <see cref="ScheduleNoteItem"/>）：
/// 长期备注按课程名，单次备注按「日期 + 节次段 + 课程名」。手机端照这份规则算键，
/// 两端写下的备注才能对上同一条。
/// </para>
/// <para>
/// 每条备注带 <c>updatedAt</c> 与 <c>rev</c>：前者是两端冲突的唯一裁决依据，
/// 后者是服务端发号的版本。删除留墓碑（<c>deleted</c>）而不是直接抹掉，
/// 否则另一端「没收到」会被当成「没改过」，删掉的备注会自己长回来。
/// </para>
/// </summary>
public sealed class ScheduleNoteStore : IScheduleNoteHost
{
    /// <summary>一条备注。字段与 <see cref="ScheduleNoteItem"/> 一一对应，只是键不进文件（键就是字典的 key）。</summary>
    private sealed class Entry
    {
        [JsonPropertyName("body")] public string Body { get; set; } = string.Empty;
        [JsonPropertyName("deleted")] public bool Deleted { get; set; }
        [JsonPropertyName("updatedAt")] public long UpdatedAt { get; set; }
        [JsonPropertyName("rev")] public long Rev { get; set; }
    }

    private sealed class NoteFile
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 3;

        /// <summary>长期备注：课程名 → 备注。</summary>
        [JsonPropertyName("notes")] public Dictionary<string, Entry> Notes { get; set; } =
            new(StringComparer.Ordinal);

        /// <summary>单次备注：「日期|节次段|课程名」→ 备注。</summary>
        [JsonPropertyName("once")] public Dictionary<string, Entry> Once { get; set; } =
            new(StringComparer.Ordinal);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<string, Entry> _long = new(StringComparer.Ordinal);
    private Dictionary<string, Entry> _once = new(StringComparer.Ordinal);

    /// <summary>
    /// 指向指定文件。文件不存在或读坏时保持空表并记一条调试日志——备注丢了不该拦住程序启动。
    /// </summary>
    public ScheduleNoteStore(string path)
    {
        _path = path;
        (_long, _once) = Read();
    }

    public string Path => _path;

    /// <summary>有条目的长期备注数（墓碑不算）。</summary>
    public int LongCount { get { lock (_gate) return _long.Values.Count(Live); } }

    /// <summary>有条目的单次备注数（墓碑不算）。</summary>
    public int OnceCount { get { lock (_gate) return _once.Values.Count(Live); } }

    private static bool Live(Entry e) => !e.Deleted && !string.IsNullOrWhiteSpace(e.Body);

    // ---------------- 读盘 ----------------

    private (Dictionary<string, Entry> Long, Dictionary<string, Entry> Once) Read()
    {
        var empty = (
            new Dictionary<string, Entry>(StringComparer.Ordinal),
            new Dictionary<string, Entry>(StringComparer.Ordinal));

        try
        {
            if (!File.Exists(_path)) return empty;

            var raw = File.ReadAllText(_path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(raw)) return empty;

            // 用 JsonNode 而不是强类型反序列化：v1/v2 的 notes 是「键 → 字符串」，
            // v3 是「键 → 对象」，两种格式得在同一遍里认出来，老文件才不会读丢。
            var root = JsonNode.Parse(raw) as JsonObject;
            if (root is null) return empty;

            var stamp = new DateTimeOffset(File.GetLastWriteTimeUtc(_path)).ToUnixTimeMilliseconds();

            // 老文件里的单次键是「日期|节次|课程名」，课程名可能带多余空白；
            // 读进来就按本端口径归一，否则 GetOnce 算出的键和文件里的键对不上。
            var once = new Dictionary<string, Entry>(StringComparer.Ordinal);
            foreach (var (key, entry) in ReadLayer(root["once"], stamp))
                once[NormalizeOnceKey(key)] = entry;

            return (ReadLayer(root["notes"], stamp), once);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"课表备注读取失败：{ex.Message}");
            return empty;
        }
    }

    /// <summary>
    /// 读一层备注。老版本这里存的是纯字符串（没有时间戳与版本），
    /// 迁移时补一个「文件最后写入时间」当 updatedAt——这样老备注会被当成最近改过的，
    /// 首次同步推上去后，手机端那些更早的同名备注会让位给电脑端这份。
    /// </summary>
    private static Dictionary<string, Entry> ReadLayer(JsonNode? node, long legacyStamp)
    {
        var map = new Dictionary<string, Entry>(StringComparer.Ordinal);
        if (node is not JsonObject obj) return map;

        foreach (var (key, value) in obj)
        {
            if (string.IsNullOrWhiteSpace(key)) continue;

            if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
            {
                // v1/v2：直接是正文
                if (string.IsNullOrWhiteSpace(text)) continue;
                map[key] = new Entry { Body = text, UpdatedAt = legacyStamp };
                continue;
            }

            if (value is not JsonObject item) continue;

            var entry = new Entry
            {
                Body = item["body"]?.GetValue<string>() ?? string.Empty,
                Deleted = item["deleted"]?.GetValue<bool>() ?? false,
                UpdatedAt = item["updatedAt"]?.GetValue<long>() ?? legacyStamp,
                Rev = item["rev"]?.GetValue<long>() ?? 0,
            };

            // 既没正文也不是墓碑的行没有意义，丢掉
            if (!entry.Deleted && string.IsNullOrWhiteSpace(entry.Body)) continue;
            map[key] = entry;
        }

        return map;
    }

    // ---------------- 长期备注（按课程名） ----------------

    public string GetLong(string course)
    {
        if (string.IsNullOrWhiteSpace(course)) return string.Empty;
        lock (_gate)
        {
            return _long.TryGetValue(course.Trim(), out var e) && Live(e) ? e.Body : string.Empty;
        }
    }

    public bool HasLong(string course) => !string.IsNullOrWhiteSpace(GetLong(course));

    /// <summary>写长期备注；空文本视为删除这一条。返回是否落盘成功。</summary>
    public bool SetLong(string course, string? text) => Set(_long, CourseKey(course), text);

    public bool RemoveLong(string course) => SetLong(course, null);

    // ---------------- 单次备注（按某一天的一节课） ----------------

    /// <summary>
    /// 单次备注的键：日期 + 节次段 + 课程名，与手机端算出来的完全一致。
    /// 不含 uid（uid 里编了教室与周次，换教室会变），也不含时刻（调课改时间不算换课）。
    /// </summary>
    public static string OnceKey(string date, int slot, string course) =>
        ScheduleNoteItem.OnceId(date, slot, course)[ScheduleNoteItem.OncePrefix.Length..];

    /// <summary>单次备注的键，直接从事件取。</summary>
    public static string OnceKey(ScheduleEvent e) =>
        OnceKey(e.Date, e.Slot, e.Name);

    public string GetOnce(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        lock (_gate) return _once.TryGetValue(NormalizeOnceKey(key), out var e) && Live(e) ? e.Body : string.Empty;
    }

    public string GetOnce(ScheduleEvent e) => GetOnce(OnceKey(e));

    public bool HasOnce(ScheduleEvent e) => !string.IsNullOrWhiteSpace(GetOnce(e));

    /// <summary>写单次备注；空文本视为删除这一条。返回是否落盘成功。</summary>
    public bool SetOnce(string key, string? text) =>
        Set(_once, string.IsNullOrWhiteSpace(key) ? key : NormalizeOnceKey(key), text);

    public bool RemoveOnce(string key) => SetOnce(key, null);

    // ---------------- 写入 ----------------

    /// <summary>长期备注的字典键：与同步协议同一套归一化，两端口径一致才对得上。</summary>
    private static string CourseKey(string? course) => ScheduleNoteItem.NormalizeCourse(course);

    /// <summary>
    /// 写一条。空正文 = 打墓碑（保留时间戳与 rev，让另一端也删掉），
    /// 非空 = 正常改写并顶新时间戳。
    /// </summary>
    private bool Set(Dictionary<string, Entry> layer, string? rawKey, string? text)
    {
        var key = (rawKey ?? string.Empty).Trim();
        if (key.Length == 0) return false;

        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var next = new Dictionary<string, Entry>(layer, StringComparer.Ordinal);

            next.TryGetValue(key, out var old);
            var blank = string.IsNullOrWhiteSpace(text);

            // 已经是墓碑且这次也是清空：没有实际变化，不写盘也不顶时间戳
            if (blank && old is { Deleted: true }) return true;

            // 从来没有过、这次也是清空：不留墓碑。否则每点一次「清空」就往快照和服务器塞一条空壳
            if (blank && old is null) return true;

            next[key] = new Entry
            {
                Body = blank ? string.Empty : text!,
                Deleted = blank,
                UpdatedAt = now,
                Rev = old?.Rev ?? 0,
            };

            var isLong = ReferenceEquals(layer, _long);
            var ok = isLong ? Write(next, _once) : Write(_long, next);
            if (!ok) return false;

            if (isLong) _long = next;
            else _once = next;
            return true;
        }
    }

    /// <summary>写入磁盘。调用方必须已持有锁。</summary>
    private bool Write(Dictionary<string, Entry> longNotes, Dictionary<string, Entry> onceNotes)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            File.WriteAllText(_path, JsonSerializer.Serialize(new NoteFile
            {
                Version = 3,
                Notes = longNotes,
                Once = onceNotes,
            }, JsonOptions), Utf8NoBom);
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"课表备注写入失败：{ex.Message}");
            return false;
        }
    }

    // ---------------- 标记回写 ----------------

    /// <summary>把「有长期备注 / 有单次备注」两个标记写回内存事件，返回被标记的事件数。</summary>
    public int ApplyTo(IEnumerable<ScheduleEvent> events)
    {
        var marked = 0;
        lock (_gate)
        {
            foreach (var e in events)
            {
                e.HasNote = _long.TryGetValue(CourseKey(e.Name), out var l) && Live(l);
                e.HasOnceNote = _once.TryGetValue(OnceKey(e), out var o) && Live(o);
                if (e.HasNote || e.HasOnceNote) marked++;
            }
        }
        return marked;
    }

    // ---------------- 同步（IScheduleNoteHost） ----------------

    /// <summary>本地全量快照（含墓碑）。键按协议前缀标出长期 / 单次。</summary>
    public IReadOnlyList<ScheduleNoteItem> Snapshot()
    {
        lock (_gate)
        {
            var list = new List<ScheduleNoteItem>(_long.Count + _once.Count);

            foreach (var (course, e) in _long)
            {
                list.Add(new ScheduleNoteItem
                {
                    Id = ScheduleNoteItem.LongId(course),
                    Body = e.Body,
                    Deleted = e.Deleted,
                    UpdatedAt = e.UpdatedAt,
                    Rev = e.Rev,
                });
            }

            foreach (var (key, e) in _once)
            {
                list.Add(new ScheduleNoteItem
                {
                    Id = ScheduleNoteItem.OncePrefix + key,
                    Body = e.Body,
                    Deleted = e.Deleted,
                    UpdatedAt = e.UpdatedAt,
                    Rev = e.Rev,
                });
            }

            return list;
        }
    }

    /// <summary>
    /// 落服务端版本，返回真正被改写的条数。
    /// 规则与任务一致：服务端 updated_at 更新才覆盖正文与墓碑；时间相同只对齐 rev。
    /// 本地有、服务端没有的条目保持原样——它还没推上去，不是被删了。
    /// </summary>
    public int ApplyServer(IReadOnlyList<ScheduleNoteItem> items)
    {
        if (items.Count == 0) return 0;

        lock (_gate)
        {
            var longNext = new Dictionary<string, Entry>(_long, StringComparer.Ordinal);
            var onceNext = new Dictionary<string, Entry>(_once, StringComparer.Ordinal);
            var changed = 0;

            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.Id)) continue;

                var isLong = item.Id.StartsWith(ScheduleNoteItem.LongPrefix, StringComparison.Ordinal);
                var isOnce = item.Id.StartsWith(ScheduleNoteItem.OncePrefix, StringComparison.Ordinal);
                if (!isLong && !isOnce) continue;

                var raw = item.Id[(isLong ? ScheduleNoteItem.LongPrefix.Length : ScheduleNoteItem.OncePrefix.Length)..];
                if (raw.Length == 0) continue;

                // 键按本端口径归一：旧版本手机端或手写客户端可能送来没归一的键，
                // 原样存下来就会和 GetLong / GetOnce 用的键对不上，读不到自己刚同步下来的内容。
                var key = isLong ? ScheduleNoteItem.NormalizeCourse(raw) : NormalizeOnceKey(raw);
                if (key.Length == 0) continue;

                var layer = isLong ? longNext : onceNext;
                layer.TryGetValue(key, out var mine);

                if (mine is null)
                {
                    // 服务端有、本地没有：墓碑就别落，省得留一堆空壳
                    if (item.Deleted) continue;
                    layer[key] = new Entry
                    {
                        Body = item.Body,
                        Deleted = false,
                        UpdatedAt = item.UpdatedAt,
                        Rev = item.Rev,
                    };
                    changed++;
                    continue;
                }

                if (item.UpdatedAt > mine.UpdatedAt)
                {
                    var blank = item.Deleted || string.IsNullOrWhiteSpace(item.Body);
                    mine.Body = blank ? string.Empty : item.Body;
                    mine.Deleted = blank;
                    mine.UpdatedAt = item.UpdatedAt;
                    mine.Rev = item.Rev;
                    changed++;
                }
                else if (item.Rev != mine.Rev)
                {
                    // 内容一样，只是版本号落后：对齐 rev 即可，不算改动
                    mine.Rev = item.Rev;
                }
            }

            if (changed == 0)
            {
                // rev 对齐也要落盘，否则下一轮又会比一次
                if (!SameAs(longNext, _long) || !SameAs(onceNext, _once)) Write(longNext, onceNext);
                _long = longNext;
                _once = onceNext;
                return 0;
            }

            if (!Write(longNext, onceNext)) return 0;
            _long = longNext;
            _once = onceNext;
            return changed;
        }
    }

    /// <summary>把「日期|节次|课程名」的课程名段归一，其余原样。</summary>
    private static string NormalizeOnceKey(string raw)
    {
        var parts = raw.Split('|');
        if (parts.Length < 3) return raw.Trim();

        var course = string.Join('|', parts.Skip(2));
        return OnceKey(parts[0], int.TryParse(parts[1], out var slot) ? slot : 1, course);
    }

    private static bool SameAs(Dictionary<string, Entry> a, Dictionary<string, Entry> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (key, e) in a)
        {
            if (!b.TryGetValue(key, out var other)) return false;
            if (e.Body != other.Body || e.Deleted != other.Deleted ||
                e.UpdatedAt != other.UpdatedAt || e.Rev != other.Rev) return false;
        }
        return true;
    }

}

/// <summary>
/// 课表备注的静态门面：指向用户数据目录里的 schedule_notes.json。
/// 独立于 schedule.json / schedule.ics，所以导入、清空、重新同步课表都不会删掉用户写的内容。
/// 具体逻辑见 <see cref="ScheduleNoteStore"/>。
/// </summary>
public static class ScheduleNotes
{
    /// <summary>写入位置固定在用户数据目录，和课表本体一致；读取时兼容 exe 同目录的旧文件。</summary>
    public static string FilePath => DataPaths.Write("schedule_notes.json");

    private static ScheduleNoteStore Store = CreateStore();

    /// <summary>同步客户端要的那份读写口子。</summary>
    public static IScheduleNoteHost Host => Store;

    /// <summary>
    /// 把门面指向另一个文件。**只给测试用**：静态门面默认落在真实用户目录，
    /// 界面测试直接调它就会把内容写进用户自己的 schedule_notes.json。
    /// 传 null 恢复成真实文件。
    /// </summary>
    internal static void UseForTests(string? path) =>
        Store = path is null ? CreateStore() : new ScheduleNoteStore(path);

    private static ScheduleNoteStore CreateStore()
    {
        var target = FilePath;

        // 旧版本把备注写在 exe 同目录；升级后统一搬到用户数据目录。
        // 顺序很重要：先把旧内容读进来、写到新位置，再以新位置为准，
        // 否则每次保存都会写回 exe 目录——那里可能是只读的 Program Files。
        if (DataPaths.FindReadable("schedule_notes.json") is { } legacy &&
            !string.Equals(legacy, target, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(target))
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                    File.Copy(legacy, target, overwrite: false);
                }
            }
            catch (Exception ex)
            {
                // 搬不动就退回读旧位置：至少还能读，写入失败会由 Set* 报告
                System.Diagnostics.Debug.WriteLine($"课表备注迁移失败：{ex.Message}");
                return new ScheduleNoteStore(legacy);
            }
        }

        return new ScheduleNoteStore(target);
    }

    public static int Count => Store.LongCount;

    public static int OnceCount => Store.OnceCount;

    public static string GetLong(string course) => Store.GetLong(course);

    public static bool HasLong(string course) => Store.HasLong(course);

    public static bool SetLong(string course, string? text) => Store.SetLong(course, text);

    public static bool RemoveLong(string course) => Store.RemoveLong(course);

    public static string OnceKey(string date, int slot, string course) =>
        ScheduleNoteStore.OnceKey(date, slot, course);

    public static string OnceKey(ScheduleEvent e) => ScheduleNoteStore.OnceKey(e);

    public static string GetOnce(string key) => Store.GetOnce(key);

    public static string GetOnce(ScheduleEvent e) => Store.GetOnce(e);

    public static bool HasOnce(ScheduleEvent e) => Store.HasOnce(e);

    public static bool SetOnce(string key, string? text) => Store.SetOnce(key, text);

    public static bool RemoveOnce(string key) => Store.RemoveOnce(key);

    public static int ApplyTo(IEnumerable<ScheduleEvent> events) => Store.ApplyTo(events);
}
