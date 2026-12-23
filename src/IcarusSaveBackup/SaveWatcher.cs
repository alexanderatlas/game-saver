namespace IcarusSaveBackup;

public sealed class SaveWatcher : IDisposable
{
    private readonly BackupService _backup;
    private readonly SynchronizationContext? _sync;
    private readonly object _gate = new();
    private FileSystemWatcher? _watcher;
    private System.Threading.Timer? _debounce;
    private System.Threading.Timer? _folderRetry;
    private System.Threading.Timer? _poll;
    private System.Threading.Timer? _sessionPoll;
    private volatile bool _gameSeen;
    private AppSettings _settings;
    private bool _backupRunning;
    private bool _pendingBackup;
    private bool _held;
    private bool _restorePause;
    private bool _disposed;

    public SaveWatcher(AppSettings settings, BackupService backup, SynchronizationContext? sync = null)
    {
        _settings = settings;
        _backup = backup;
        _sync = sync;
        _held = settings.HoldBackups;
    }

    public event Action<string>? StatusChanged;

    public bool IsWatching { get; private set; }
    public bool IsHeld
    {
        get { lock (_gate) return _held; }
    }

    public string WatchPath => AppConfig.WatchFolder(_settings);

    public void UpdateSettings(AppSettings settings)
    {
        lock (_gate)
        {
            _settings = settings;
            _backup.Settings = settings;
            _held = settings.HoldBackups;
        }

        Restart();
    }

    public void Start()
    {
        Restart();
        SetStatus(CurrentStatus());
    }

    public void SetHeld(bool held)
    {
        lock (_gate)
        {
            if (_held == held)
            {
                return;
            }

            _held = held;
            _settings.HoldBackups = held;
            if (held)
            {
                CancelPendingWork();
            }
        }

        if (held)
        {
            StopAllWatching();
            AppLog.Info("Hold on: stopped watching and backups.");
            SetStatus(CurrentStatus());
            return;
        }

        AppLog.Info("Hold off: watching resumes.");
        Restart();
        RequestBackup("resume");
    }

    public void PauseWatching()
    {
        lock (_gate)
        {
            _restorePause = true;
            CancelPendingWork();
        }

        StopAllWatching();
        SetStatus("Restore in progress...");
    }

    public void ResumeWatching()
    {
        lock (_gate)
        {
            _restorePause = false;
        }

        Restart();
    }

    public void RequestBackup(string reason)
    {
        if (IsHeld)
        {
            AppLog.Info($"Skipped {reason} backup; hold is on.");
            return;
        }

        ThreadPool.QueueUserWorkItem(_ => RunBackup(reason));
    }

    private void Restart()
    {
        StopAllWatching();

        bool held;
        bool paused;
        lock (_gate)
        {
            held = _held;
            paused = _restorePause;
        }

        if (held || paused)
        {
            SetStatus(CurrentStatus());
            return;
        }

        var path = WatchPath;
        if (Directory.Exists(path))
        {
            Attach(path);
            return;
        }

        IsWatching = false;
        AppLog.Warn($"Watch folder not found yet: {path}");
        SetStatus(CurrentStatus());
        _folderRetry ??= new System.Threading.Timer(_ =>
        {
            if (!IsHeld && !IsRestorePaused && Directory.Exists(WatchPath))
            {
                Restart();
            }
        }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
    }

    private bool IsRestorePaused
    {
        get { lock (_gate) return _restorePause; }
    }

    private void Attach(string path)
    {
        var watcher = new FileSystemWatcher(path)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            InternalBufferSize = 64 * 1024,
            Filter = "*.*"
        };

        watcher.Created += OnChanged;
        watcher.Changed += OnChanged;
        watcher.Renamed += OnRenamed;
        watcher.Error += OnError;
        watcher.EnableRaisingEvents = true;
        _watcher = watcher;
        IsWatching = true;
        _poll ??= new System.Threading.Timer(_ =>
        {
            if (IsHeld || IsRestorePaused)
            {
                return;
            }

            if (HasNewerSaveThanBackup())
            {
                RequestBackup("poll");
            }
        }, null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(2));
        // A game exit may follow the last filesystem event by several minutes.
        _sessionPoll = new System.Threading.Timer(_ =>
        {
            if (IsHeld || IsRestorePaused || !(_settings.ProtectSessionStart || _settings.ProtectSessionEnd)) return;
            if (GameProcess.IsIcarusRunning()) _gameSeen = true;
            else if (_gameSeen && !SaveStillWriting(_settings)) RunBackup("game exit");
        }, null, TimeSpan.Zero, TimeSpan.FromSeconds(15));
        AppLog.Info($"Watching {path}");
        SetStatus(CurrentStatus());
    }

    private void OnRenamed(object sender, RenamedEventArgs e) => Consider(e.FullPath);

    private void OnChanged(object sender, FileSystemEventArgs e) => Consider(e.FullPath);

    private void OnError(object sender, ErrorEventArgs e)
    {
        AppLog.Error("Folder watcher error; restarting.", e.GetException());
        Restart();
    }

    private void Consider(string path)
    {
        if (IsHeld || IsRestorePaused)
        {
            return;
        }

        AppSettings settings;
        lock (_gate)
        {
            settings = _settings;
        }

        if (!SaveFilter.IsTriggerFile(path, settings))
        {
            return;
        }

        lock (_gate)
        {
            if (_held || _restorePause)
            {
                return;
            }

            var delay = TimeSpan.FromSeconds(settings.DebounceSeconds);
            _debounce?.Dispose();
            _debounce = new System.Threading.Timer(_ => OnDebounceElapsed(), null, delay, Timeout.InfiniteTimeSpan);
        }

        SetStatus($"Save detected; backing up in {settings.DebounceSeconds}s");
    }

    private void OnDebounceElapsed()
    {
        AppSettings settings;
        lock (_gate)
        {
            settings = _settings;
            if (_held || _restorePause)
            {
                return;
            }
        }

        if (SaveStillWriting(settings))
        {
            var delay = TimeSpan.FromSeconds(settings.DebounceSeconds);
            lock (_gate)
            {
                if (_held || _restorePause)
                {
                    return;
                }

                _debounce?.Dispose();
                _debounce = new System.Threading.Timer(_ => OnDebounceElapsed(), null, delay, Timeout.InfiniteTimeSpan);
            }

            SetStatus($"Save still writing; waiting {settings.DebounceSeconds}s");
            return;
        }

        RunBackup("save");
    }

    private bool SaveStillWriting(AppSettings settings)
    {
        try
        {
            var path = WatchPath;
            if (!Directory.Exists(path))
            {
                return false;
            }

            var newest = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Where(file => SaveFilter.IsTriggerFile(file, settings))
                .Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();

            if (newest == DateTime.MinValue)
            {
                return false;
            }

            return DateTime.UtcNow - newest < TimeSpan.FromSeconds(settings.DebounceSeconds);
        }
        catch
        {
            return false;
        }
    }

    private bool HasNewerSaveThanBackup()
    {
        try
        {
            var path = WatchPath;
            if (!Directory.Exists(path))
            {
                return false;
            }

            AppSettings settings;
            lock (_gate)
            {
                settings = _settings;
            }

            var newest = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                .Where(file => SaveFilter.IsTriggerFile(file, settings))
                .Select(File.GetLastWriteTimeUtc)
                .DefaultIfEmpty(DateTime.MinValue)
                .Max();

            if (newest == DateTime.MinValue)
            {
                return false;
            }

            return _backup.LastSuccessUtc is not { } last || newest > last + TimeSpan.FromSeconds(1);
        }
        catch
        {
            return false;
        }
    }

    private void RunBackup(string reason)
    {
        lock (_gate)
        {
            if (_held || _restorePause)
            {
                return;
            }

            if (_backupRunning)
            {
                _pendingBackup = true;
                return;
            }

            _backupRunning = true;
        }

        try
        {
            SetStatus("Writing zip backup...");
            var playing = GameProcess.IsIcarusRunning();
            if (playing) _gameSeen = true;
            var ending = !playing && _gameSeen;
            var result = _backup.Run(reason, playing, ending);
            if (ending && result.Success) _gameSeen = false;
        }
        finally
        {
            var again = false;
            lock (_gate)
            {
                _backupRunning = false;
                if (_pendingBackup && !_held && !_restorePause)
                {
                    _pendingBackup = false;
                    again = true;
                }
                else
                {
                    _pendingBackup = false;
                }
            }

            if (again)
            {
                RunBackup("save");
            }
            else if (IsHeld)
            {
                SetStatus(CurrentStatus());
            }
        }
    }

    private string CurrentStatus()
    {
        if (IsHeld)
        {
            return "On hold — not watching";
        }

        if (IsRestorePaused)
        {
            return "Restore in progress...";
        }

        return IsWatching ? $"Watching {WatchPath}" : $"Waiting for {WatchPath}";
    }

    private void SetStatus(string text)
    {
        if (_sync is not null)
        {
            _sync.Post(_ => StatusChanged?.Invoke(text), null);
        }
        else
        {
            StatusChanged?.Invoke(text);
        }
    }

    private void CancelPendingWork()
    {
        _debounce?.Dispose();
        _debounce = null;
        _pendingBackup = false;
    }

    private void StopAllWatching()
    {
        StopPoll();
        StopFolderRetry();
        StopWatcher();
        lock (_gate)
        {
            CancelPendingWork();
        }
    }

    private void StopWatcher()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        IsWatching = false;
    }

    private void StopPoll()
    {
        _sessionPoll?.Dispose();
        _sessionPoll = null;
        _poll?.Dispose();
        _poll = null;
    }

    private void StopFolderRetry()
    {
        _folderRetry?.Dispose();
        _folderRetry = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopAllWatching();
    }
}
