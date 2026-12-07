namespace MusicExplorer.Infrastructure;

/// <summary>操作がファイルをどう扱うか（同時実行してよいかの判定に使う）</summary>
public enum FileAccessKind
{
    /// <summary>読むだけ（プレイヤーへの転送元、整理の COPY / DRY_RUN の入力など）</summary>
    Read,
    /// <summary>中身を書き換える（タグ・ReplayGain・歌詞の埋め込みなど）</summary>
    Write,
    /// <summary>移動・削除・置き換えで、元の場所からファイルがなくなる（MOVE・ごみ箱・元に戻す・プレイヤーからの移動など）</summary>
    Relocate,
}

/// <summary>同時に実行できない操作と重なったファイル</summary>
public sealed record FileReservationConflict(string Path, string OtherOperation);

/// <summary>ほかの操作が使っているファイルと重なるため、操作を始められなかった</summary>
public sealed class FileReservationConflictException : IOException
{
    public FileReservationConflictException(string operation, IReadOnlyList<FileReservationConflict> conflicts)
        : base(BuildMessage(operation, conflicts))
    {
        Conflicts = conflicts;
    }

    public IReadOnlyList<FileReservationConflict> Conflicts { get; }

    private static string BuildMessage(string operation, IReadOnlyList<FileReservationConflict> conflicts)
    {
        var others = string.Join("・", conflicts.Select(c => $"「{c.OtherOperation}」").Distinct());
        var sample = conflicts[0].Path;
        var more = conflicts.Count > 1 ? $" ほか {conflicts.Count - 1:N0} 件" : "";
        return $"{others}で使用中のファイルと重なるため、「{operation}」は今は実行できません。\n" +
               $"（重なっているファイル: {sample}{more}）\n\n" +
               $"{others}が終わってからもう一度実行してください。重ならないファイルの操作はそのまま並行して実行できます。";
    }
}

/// <summary>
/// 複数の処理（整理・プレイヤー転送・タグ書き込み・健康診断・元に戻す など）を同時に実行するための調停役。
///
/// 1. ファイル単位のロック（<see cref="Lock"/> / <see cref="LockAsync"/>）
///    コピー・移動・タグ書き込み・ハッシュ計算・タグ読み取りは、その瞬間に触っているファイルだけをロックする。
///    別のファイルを扱う処理は完全に並行して進み、同じファイルに触るときだけ順番待ちになる。
///    同じ処理の流れの中で同じファイルを重ねてロックしても（コピー → 検証のハッシュ計算など）待たない。
///
/// 2. 操作単位の予約（<see cref="Reserve"/>）
///    操作を始めるときに、扱うファイル・フォルダと扱い方を登録する。
///    ほかの操作が使っているファイルを移動・削除する（または移動・削除中のファイルを使う）場合と、
///    2 つの操作が同じファイルを書き換える場合だけ、始める前に止める。
///    プレイヤー側のファイルは「device:ストレージID|パス」の形で登録する。
/// </summary>
public sealed class FileAccessGate
{
    public static FileAccessGate Shared { get; } = new();

    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    // ---- 1. ファイル単位のロック ----

    private sealed class LockEntry
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int RefCount;
    }

    /// <summary>現在の処理の流れ（async を含む）が保持しているロック</summary>
    private sealed class HeldSet
    {
        public readonly HashSet<string> Paths = new(PathUtil.Comparer);
    }

    private readonly object _lockSync = new();
    private readonly Dictionary<string, LockEntry> _locks = new(PathUtil.Comparer);
    private readonly AsyncLocal<HeldSet?> _held = new();

    /// <summary>プレイヤー上のファイルを表すキー</summary>
    public static string DeviceKey(string storageId, string deviceFullPath) => $"device:{storageId}|{deviceFullPath}";

    /// <summary>ファイルをロックする（待つ間スレッドを止める。バックグラウンド処理用）</summary>
    public IDisposable Lock(IEnumerable<string?> paths, CancellationToken cancellationToken = default)
    {
        var (held, created, toAcquire) = Prepare(paths);
        var acquired = new List<(string Key, LockEntry Entry)>(toAcquire.Count);
        try
        {
            foreach (var key in toAcquire)
            {
                var entry = AddRef(key);
                try { entry.Semaphore.Wait(cancellationToken); }
                catch { Release(key, entry, signal: false); throw; }
                acquired.Add((key, entry));
                lock (held.Paths) held.Paths.Add(key);
            }
        }
        catch
        {
            ReleaseAll(held, acquired);
            if (created) _held.Value = null;
            throw;
        }
        return new LockHandle(this, held, created, acquired);
    }

    public IDisposable Lock(string? path, CancellationToken cancellationToken = default) => Lock([path], cancellationToken);

    /// <summary>
    /// ファイルをロックする（非同期に待つ）。
    /// 呼び出し元の処理の流れに「保持中」を記録するため、このメソッド自体は async にしていない。
    /// </summary>
    public ValueTask<IDisposable> LockAsync(IEnumerable<string?> paths, CancellationToken cancellationToken = default)
    {
        var (held, created, toAcquire) = Prepare(paths);
        if (toAcquire.Count == 0)
            return ValueTask.FromResult<IDisposable>(new LockHandle(this, held, created, []));
        return new ValueTask<IDisposable>(AcquireAsync(held, created, toAcquire, cancellationToken));
    }

    public ValueTask<IDisposable> LockAsync(string? path, CancellationToken cancellationToken = default) =>
        LockAsync([path], cancellationToken);

    /// <summary>待たずにロックを試す（UI スレッドからの単発操作用）。ほかの処理が使用中なら false</summary>
    public bool TryLock(IEnumerable<string?> paths, out IDisposable handle)
    {
        var (held, created, toAcquire) = Prepare(paths);
        var acquired = new List<(string Key, LockEntry Entry)>(toAcquire.Count);
        foreach (var key in toAcquire)
        {
            var entry = AddRef(key);
            if (!entry.Semaphore.Wait(0))
            {
                Release(key, entry, signal: false);
                ReleaseAll(held, acquired);
                if (created) _held.Value = null;
                handle = NoopHandle.Instance;
                return false;
            }
            acquired.Add((key, entry));
            lock (held.Paths) held.Paths.Add(key);
        }
        handle = new LockHandle(this, held, created, acquired);
        return true;
    }

    /// <summary>そのファイルをいずれかの処理がロック中か</summary>
    public bool IsLocked(string path)
    {
        var key = NormalizeKey(path);
        if (key == null) return false;
        lock (_lockSync)
            return _locks.TryGetValue(key, out var e) && e.Semaphore.CurrentCount == 0;
    }

    private (HeldSet Held, bool Created, List<string> ToAcquire) Prepare(IEnumerable<string?> paths)
    {
        var held = _held.Value;
        bool created = false;
        if (held == null)
        {
            held = new HeldSet();
            _held.Value = held; // 呼び出し元の流れに記録（このメソッドは同期なので呼び出し元に残る）
            created = true;
        }

        // 常に同じ順序で取得してデッドロックを防ぐ
        var toAcquire = paths
            .Select(NormalizeKey)
            .Where(k => k != null && !IsHeld(held, k!))
            .Select(k => k!)
            .Distinct(PathUtil.Comparer)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return (held, created, toAcquire);
    }

    private static bool IsHeld(HeldSet held, string key)
    {
        lock (held.Paths) return held.Paths.Contains(key);
    }

    private async Task<IDisposable> AcquireAsync(HeldSet held, bool created, List<string> toAcquire, CancellationToken ct)
    {
        var acquired = new List<(string Key, LockEntry Entry)>(toAcquire.Count);
        try
        {
            foreach (var key in toAcquire)
            {
                var entry = AddRef(key);
                try { await entry.Semaphore.WaitAsync(ct).ConfigureAwait(false); }
                catch { Release(key, entry, signal: false); throw; }
                acquired.Add((key, entry));
                lock (held.Paths) held.Paths.Add(key);
            }
        }
        catch
        {
            ReleaseAll(held, acquired);
            throw;
        }
        return new LockHandle(this, held, created, acquired);
    }

    private LockEntry AddRef(string key)
    {
        lock (_lockSync)
        {
            if (!_locks.TryGetValue(key, out var entry))
                _locks[key] = entry = new LockEntry();
            entry.RefCount++;
            return entry;
        }
    }

    private void Release(string key, LockEntry entry, bool signal)
    {
        if (signal) entry.Semaphore.Release();
        lock (_lockSync)
        {
            if (--entry.RefCount == 0)
                _locks.Remove(key);
        }
    }

    private void ReleaseAll(HeldSet held, List<(string Key, LockEntry Entry)> acquired)
    {
        foreach (var (key, entry) in acquired)
        {
            lock (held.Paths) held.Paths.Remove(key);
            Release(key, entry, signal: true);
        }
        acquired.Clear();
    }

    private sealed class LockHandle(FileAccessGate gate, HeldSet held, bool created, List<(string Key, LockEntry Entry)> acquired) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            gate.ReleaseAll(held, acquired);
            if (created && ReferenceEquals(gate._held.Value, held))
                gate._held.Value = null;
        }
    }

    private sealed class NoopHandle : IDisposable
    {
        public static readonly NoopHandle Instance = new();
        public void Dispose() { }
    }

    // ---- 2. 操作単位の予約 ----

    private sealed class Reservation(FileAccessGate gate, string operation, FileAccessKind kind, HashSet<string> files, List<string> directories)
        : IDisposable
    {
        public string Operation { get; } = operation;
        public FileAccessKind Kind { get; } = kind;
        public HashSet<string> Files { get; } = files;
        public List<string> Directories { get; } = directories;

        public void Dispose() => gate.RemoveReservation(this);
    }

    private readonly object _reservationSync = new();
    private readonly List<Reservation> _reservations = [];

    /// <summary>
    /// 操作で扱うファイル・フォルダを予約する。同時に実行できない操作と重なる場合は
    /// <see cref="FileReservationConflictException"/> を投げる（何も予約しない）。
    /// 戻り値を Dispose すると予約を解除する。
    /// </summary>
    public IDisposable Reserve(
        string operation,
        FileAccessKind kind,
        IEnumerable<string?>? files,
        IEnumerable<string?>? directories = null)
    {
        var fileSet = new HashSet<string>(PathUtil.Comparer);
        if (files != null)
            foreach (var f in files)
                if (NormalizeKey(f) is { } k) fileSet.Add(k);
        var dirList = new List<string>();
        if (directories != null)
            foreach (var d in directories)
                if (NormalizeKey(d) is { } k) dirList.Add(k);

        var candidate = new Reservation(this, operation, kind, fileSet, dirList);
        lock (_reservationSync)
        {
            var conflicts = FindConflictsLocked(candidate);
            if (conflicts.Count > 0)
                throw new FileReservationConflictException(operation, conflicts);
            _reservations.Add(candidate);
        }
        return candidate;
    }

    /// <summary>予約せずに、重なる操作があるかだけ調べる</summary>
    public IReadOnlyList<FileReservationConflict> FindConflicts(
        FileAccessKind kind, IEnumerable<string?>? files, IEnumerable<string?>? directories = null)
    {
        var fileSet = new HashSet<string>(PathUtil.Comparer);
        if (files != null)
            foreach (var f in files)
                if (NormalizeKey(f) is { } k) fileSet.Add(k);
        var dirList = new List<string>();
        if (directories != null)
            foreach (var d in directories)
                if (NormalizeKey(d) is { } k) dirList.Add(k);
        lock (_reservationSync)
            return FindConflictsLocked(new Reservation(this, "", kind, fileSet, dirList));
    }

    /// <summary>実行中・予約中の操作の名前（重複なし）</summary>
    public IReadOnlyList<string> ActiveOperations
    {
        get
        {
            lock (_reservationSync)
                return _reservations.Select(r => r.Operation).Distinct().ToList();
        }
    }

    private void RemoveReservation(Reservation r)
    {
        lock (_reservationSync) _reservations.Remove(r);
    }

    private static bool KindsConflict(FileAccessKind a, FileAccessKind b) =>
        a == FileAccessKind.Relocate || b == FileAccessKind.Relocate
        || (a == FileAccessKind.Write && b == FileAccessKind.Write);

    private List<FileReservationConflict> FindConflictsLocked(Reservation candidate)
    {
        var result = new List<FileReservationConflict>();
        foreach (var other in _reservations)
        {
            if (!KindsConflict(candidate.Kind, other.Kind)) continue;
            foreach (var path in Overlaps(candidate, other))
            {
                result.Add(new FileReservationConflict(path, other.Operation));
                if (result.Count >= 1000) return result;
            }
        }
        return result;
    }

    private static IEnumerable<string> Overlaps(Reservation a, Reservation b)
    {
        // 小さい方のファイル集合から相手の集合を引く
        var (small, large) = a.Files.Count <= b.Files.Count ? (a, b) : (b, a);
        foreach (var f in small.Files)
            if (large.Files.Contains(f)) yield return f;

        foreach (var d in b.Directories)
            foreach (var f in a.Files)
                if (IsUnder(f, d)) yield return f;
        foreach (var d in a.Directories)
            foreach (var f in b.Files)
                if (IsUnder(f, d)) yield return f;
        foreach (var da in a.Directories)
            foreach (var db in b.Directories)
                if (IsUnder(da, db) || IsUnder(db, da)) yield return da.Length >= db.Length ? da : db;
    }

    private static bool IsUnder(string child, string parent)
    {
        if (string.Equals(child, parent, Comparison)) return true;
        var prefix = parent.EndsWith(Path.DirectorySeparatorChar) || parent.EndsWith('/') || parent.EndsWith('|')
            ? parent
            : parent + Path.DirectorySeparatorChar;
        return child.StartsWith(prefix, Comparison);
    }

    private static string? NormalizeKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        // プレイヤー側（FAT / exFAT / MTP）は OS に関係なく大文字・小文字を区別しないので、小文字にそろえて比べる
        if (path.StartsWith("device:", StringComparison.Ordinal)) return path.TrimEnd('\\', '/').ToLowerInvariant();
        try { return PathUtil.NormalizeDirectory(path); }
        catch { return path; }
    }
}
