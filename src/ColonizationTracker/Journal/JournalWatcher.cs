using System.IO;
using System.Text;
using ColonizationTracker.Data;

namespace ColonizationTracker.Journal;

/// <summary>监听器状态。</summary>
public enum WatcherState
{
    /// <summary>目录存在且正在监听。</summary>
    Ok,
    /// <summary>日志目录不存在。</summary>
    DirectoryMissing,
    /// <summary>监听异常（如目录被删除、读取失败）。</summary>
    Error,
}

/// <summary>
/// ED Journal 日志监听器：FileSystemWatcher 监听目录，
/// 内部维护每个日志文件的已读偏移（FileCursors，持久化于数据库），任何文件事件后
/// 全量重扫（去抖合并），支持午夜轮转（重命名+新文件）与断行续接。
/// 游标持久化保证应用重启后从断点续读，不重复处理已有内容。
/// 所有事件在监听/定时器线程回调，订阅方自行处理线程问题。
/// </summary>
public sealed class JournalWatcher : IDisposable
{
    public event Action<ParsedJournalEvent>? JournalEvent;
    public event Action<string>? ParseWarning;
    public event Action<WatcherState>? StateChanged;

    private readonly string _directory;
    private readonly DatabaseService _db;
    private readonly Dictionary<string, long> _fileCursors = new();
    private readonly object _sync = new();
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private string _pending = "";
    private bool _hasScannedOnce;
    private bool _disposed;

    public JournalWatcher(string directory, DatabaseService db)
    {
        _directory = directory;
        _db = db;
    }

    public WatcherState State { get; private set; } = WatcherState.Error;

    public void Start()
    {
        lock (_sync)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(JournalWatcher));

            if (!Directory.Exists(_directory))
            {
                SetState(WatcherState.DirectoryMissing);
                return;
            }

            LoadCursors();
            _hasScannedOnce = _fileCursors.Count > 0; // 库中已有游标 = 非首运行

            _debounce = new Timer(_ => DrainAll(), null, 0, Timeout.Infinite);
            CreateWatcher();
            SetState(WatcherState.Ok);
        }
    }

    /// <summary>从数据库恢复已读游标（仅加载磁盘上仍存在的文件）。</summary>
    private void LoadCursors()
    {
        foreach (var name in _db.GetAllCursorNames())
        {
            if (File.Exists(name))
                _fileCursors[name] = _db.GetCursor(name) ?? 0;
        }
    }

    private void CreateWatcher()
    {
        _watcher?.Dispose();
        _watcher = new FileSystemWatcher(_directory, "*.log")
        {
            IncludeSubdirectories = false,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 65536,
        };
        _watcher.Created += (_, _) => ScheduleDrain();
        _watcher.Changed += (_, _) => ScheduleDrain();
        _watcher.Renamed += (_, _) => ScheduleDrain();
        _watcher.Deleted += (_, _) => ScheduleDrain();
        _watcher.Error += (_, e) =>
        {
            ParseWarning?.Invoke($"文件监听缓冲溢出或异常: {e.GetException()?.Message}");
            // 重启 watcher 以恢复监听
            lock (_sync)
            {
                if (_disposed) return;
                try
                {
                    CreateWatcher();
                    SetState(WatcherState.Ok);
                }
                catch (Exception ex)
                {
                    SetState(WatcherState.Error);
                    ParseWarning?.Invoke($"重启文件监听失败: {ex.Message}");
                }
            }
        };
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>去抖：文件系统事件高频触发，合并为一次扫描。</summary>
    private void ScheduleDrain()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _debounce?.Change(150, Timeout.Infinite);
        }
    }

    /// <summary>扫描目录，追读所有日志文件的新增内容。线程安全。</summary>
    private void DrainAll()
    {
        lock (_sync)
        {
            if (_disposed) return;

            string[] files;
            try
            {
                files = Directory.GetFiles(_directory, "*.log")
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            catch (Exception ex)
            {
                SetState(WatcherState.Error);
                ParseWarning?.Invoke($"读取日志目录失败: {ex.Message}");
                return;
            }

            // 清理已不存在的文件游标（内存 + 数据库）
            var existing = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            foreach (var gone in _fileCursors.Keys.Where(k => !existing.Contains(k)).ToList())
            {
                _fileCursors.Remove(gone);
                _db.DeleteCursor(gone);
            }

            if (!_hasScannedOnce)
            {
                // 首次运行：只追读最新文件（ED 文件名带 UTC 时间戳+序号，字典序即时间序），
                // 历史文件直接标记跳过，防止重启后数据翻倍。
                _hasScannedOnce = true;
                var latest = files.LastOrDefault();
                foreach (var f in files)
                {
                    long len = SafeLength(f);
                    _fileCursors[f] = f == latest ? 0 : len;
                }
            }
            else
            {
                foreach (var f in files)
                    _fileCursors.TryAdd(f, 0);
            }

            foreach (var f in files)
                DrainFile(f);
        }
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return long.MaxValue; }
    }

    private void DrainFile(string path)
    {
        long offset = _fileCursors[path];
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length <= offset) return;
            fs.Seek(offset, SeekOrigin.Begin);

            using var reader = new StreamReader(fs, Encoding.UTF8, true, 1 << 16, leaveOpen: true);
            var content = reader.ReadToEnd();
            var newOffset = fs.Position;
            if (newOffset != offset)
            {
                _fileCursors[path] = newOffset;
                _db.SetCursor(path, newOffset); // 持久化断点
            }
            ProcessContent(content);
        }
        catch (FileNotFoundException)
        {
            // 文件刚被轮转删除，游标清理交给下次全量扫描
            _fileCursors.Remove(path);
        }
        catch (IOException ex)
        {
            ParseWarning?.Invoke($"读取日志文件 {Path.GetFileName(path)} 失败: {ex.Message}");
        }
    }

    /// <summary>处理新读入的内容：拼接断行，逐行解析并派发。</summary>
    private void ProcessContent(string content)
    {
        if (content.Length == 0) return;

        var text = _pending + content;
        var lastNewline = text.LastIndexOf('\n');
        if (lastNewline < 0)
        {
            _pending = text; // 整块都是不完整行，等待后续
            return;
        }
        _pending = text[(lastNewline + 1)..];
        var complete = text.AsSpan(0, lastNewline);

        foreach (var line in complete.ToString().Split('\n'))
        {
            var ev = JournalParser.TryParseLine(line);
            if (ev is null)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    ParseWarning?.Invoke($"无法解析的日志行: {Truncate(line, 120)}");
                continue;
            }
            if (ev.Kind != JournalEventKind.Other)
                JournalEvent?.Invoke(ev);
        }
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";

    /// <summary>停止监听并处理完已落盘内容（应用关闭时调用，防丢尾部数据）。</summary>
    public void Stop()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _watcher?.Dispose();
            _watcher = null;
            _debounce?.Dispose();
            _debounce = null;
            DrainAll();
        }
    }

    private void SetState(WatcherState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(state);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _watcher?.Dispose();
            _debounce?.Dispose();
        }
    }
}
