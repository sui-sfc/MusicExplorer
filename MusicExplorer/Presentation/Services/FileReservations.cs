using MusicExplorer.Infrastructure;

namespace MusicExplorer.Presentation.Services;

/// <summary>
/// 画面から始める操作のファイル予約。重なる処理が実行中なら理由を表示して null を返す
/// （重ならない操作はそのまま並行して実行できる）。
/// </summary>
internal static class FileReservations
{
    public const string ConflictTitle = "同じファイルを使う処理が実行中です";

    public static IDisposable? TryReserve(
        string operation,
        params (FileAccessKind Kind, IEnumerable<string?>? Files, IEnumerable<string?>? Directories)[] scopes)
    {
        var acquired = new List<IDisposable>(scopes.Length);
        try
        {
            foreach (var (kind, files, dirs) in scopes)
                acquired.Add(FileAccessGate.Shared.Reserve(operation, kind, files, dirs));
            return new Composite(acquired);
        }
        catch (FileReservationConflictException ex)
        {
            foreach (var a in acquired) a.Dispose();
            Dialogs.Info(ex.Message, ConflictTitle);
            return null;
        }
    }

    public static IDisposable? TryReserve(string operation, FileAccessKind kind, IEnumerable<string?>? files, IEnumerable<string?>? directories = null) =>
        TryReserve(operation, (kind, files, directories));

    private sealed class Composite(List<IDisposable> items) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var i in items) i.Dispose();
        }
    }
}
