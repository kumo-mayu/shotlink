

namespace ShotLink.Core;

/// <summary>画像ファイルを明るさの並びにする。App の側で WIC を使う（Core は画像の形式を知らない）</summary>
public interface IImageLoader
{
    /// <summary>写し取ったバイト列から読む。読めなければ null（壊れている・対応していない形式）</summary>
    /// <param name="name">ログに出す名前</param>
    GrayImage? TryLoad(byte[] data, string name);
}

/// <summary>決めたことを実際に行う（開く・知らせる・履歴に残す）。App が通知の部品で受ける</summary>
public interface IQrSink
{
    /// <summary>1枚の写真から決めたこと（位置の順）。空のときは呼ばれない</summary>
    void Handle(QrBatch batch, string photo);

    /// <summary>
    /// 手で選んだ画像（ManualRead）に QR が無かった・画像を読めなかった。見張りで来た写真では呼ばれない：
    /// 撮った写真の多くには QR が無いので、毎回知らせると邪魔になる。手で選んだときは、何も出ないと動いたかが分からない
    /// </summary>
    void NothingFound(string photo, bool unreadable);
}

/// <summary>
/// 現れた写真を1枚ずつ順に処理する（仕様書 3.3「裏のスレッドで、1枚ずつ順に」）。
/// 続けて撮ると写真が次々に来るが、8K を並べて読むとメモリが数百 MB 単位で膨らむので、並べない
/// </summary>
public sealed class PhotoProcessor : IAsyncDisposable
{
    /// <summary>
    /// 手で選んだ画像の、書き終わりを待つ長さ。選んだ画像は書き終わっているので、待つのは壊れた画像のときだけになる。
    /// 見張りと同じ 10 秒だと、壊れた画像1枚で後ろの画像も 10 秒待たされた（2026-12-04 に確かめた）。
    /// 終わりの印の無い JPEG を読む分（大きさが FileReadyWaiter.QuietPeriod の 1 秒変わらない）は残す
    /// </summary>
    public static readonly TimeSpan ManualTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 手で読む画像を待たせておける数。Explorer は1回に 15 個までしか渡さないので、人の操作では届かない。
    /// 受け口へは同じユーザーのほかのプロセスも送れるので、送り続けられても行列が膨らみ続けないように上限を置く（2026-12-04、Codex の点検 #4）
    /// </summary>
    public const int MaxPendingManual = 1000;

    // 見張りの写真と手で読む画像は別の行列にし、見張りを先に読む。撮った写真は、撮ってすぐ知らせるのが ShotLink の用事なので、
    // 手で読む画像（壊れた画像なら 1 枚 2 秒待つ）を何百も送られても、後回しにしない（2026-12-04、Codex の点検 #4）
    readonly object _gate = new();
    readonly Queue<string> _watched = new();
    readonly Queue<string> _manual = new();
    readonly HashSet<string> _manualQueued = new(StringComparer.OrdinalIgnoreCase);
    readonly SemaphoreSlim _ready = new(0);
    bool _completed;
    readonly FileReadyWaiter _waiter;
    readonly IImageLoader _loader;
    readonly QrReader _reader;
    readonly QrDispatcher _dispatcher;
    readonly Func<DispatchOptions> _options;
    readonly IQrSink _sink;
    readonly Action<string> _log;
    readonly CancellationTokenSource _stop = new();
    readonly Task _loop;
    int _pending;

    public PhotoProcessor(FileReadyWaiter waiter, IImageLoader loader, QrReader reader, QrDispatcher dispatcher,
        Func<DispatchOptions> options, IQrSink sink, Action<string> log)
    {
        _waiter = waiter;
        _loader = loader;
        _reader = reader;
        _dispatcher = dispatcher;
        _options = options;
        _sink = sink;
        _log = log;
        _loop = Task.Run(LoopAsync);
        _loop.ContinueWith(t => Stopped?.Invoke(t.Exception!.GetBaseException()), TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>
    /// 写真を読めなかった（書き込みが終わらない・画像として読めない・途中で失敗した）。裏のスレッドから呼ばれる。
    /// 見張りの「見た」の控えから外し、同じ場所に置き直されたら読み直せるようにするため
    /// </summary>
    public event Action<string>? PhotoFailed;

    /// <summary>
    /// 処理の繰り返しそのものが止まった。ここに来たら、以後の写真は読まれない。
    /// 起きないはずだが、起きたときに「見張っています」のまま黙らないよう、知らせる口を残す
    /// </summary>
    public event Action<Exception>? Stopped;

    /// <param name="manual">
    /// 手で選んだ画像（ManualRead）。開く・まとめるの決まりは見張りと同じにする（2026-12-04 ユーザー判断）。
    /// 違うのは、QR が無い・読めないときに知らせること（IQrSink.NothingFound）と、見張りの控えに触れないこと
    /// </param>
    public void Enqueue(string path, bool manual = false)
    {
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            if (manual)
            {
                // 同じ画像がまだ待っていれば、1回にまとめる
                if (_manualQueued.Contains(path))
                {
                    return;
                }

                if (_manual.Count >= MaxPendingManual)
                {
                    Log($"手で読む画像が多すぎるので読まない：{Path.GetFileName(path)}");
                    return;
                }

                _manualQueued.Add(path);
                _manual.Enqueue(path);
            }
            else
            {
                _watched.Enqueue(path);
            }

            _pending++;
        }

        _ready.Release();
    }

    /// <summary>次に読む物。見張りの写真を先にする。無ければ null（終わりの合図）</summary>
    (string Path, bool Manual)? Next()
    {
        lock (_gate)
        {
            if (_watched.TryDequeue(out var watched))
            {
                return (watched, false);
            }

            if (_manual.TryDequeue(out var manual))
            {
                _manualQueued.Remove(manual);
                return (manual, true);
            }

            return null;
        }
    }

    /// <summary>試験のため：今ある分を全部処理し終えたら終わる</summary>
    public async Task CompleteAsync()
    {
        Complete();
        await _loop;
    }

    void Complete()
    {
        lock (_gate)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
        }

        // 行列の1件ごとに1回、終わりの合図に1回、待ちを解く
        _ready.Release();
    }

    public async ValueTask DisposeAsync()
    {
        Complete();
        await _stop.CancelAsync();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }

        _stop.Dispose();
        _ready.Dispose();
    }

    async Task LoopAsync()
    {
        while (true)
        {
            await _ready.WaitAsync(_stop.Token);
            if (Next() is not { } next)
            {
                // 行列が空のときに解かれるのは、終わりの合図だけ
                return;
            }

            var (path, manual) = next;

            try
            {
                await ProcessAsync(path, manual, _stop.Token);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception e)
            {
                // 1枚で落ちて見張り全体が止まらないように。何が起きたかはログで追う。
                // 例外の文は書かない：渡した先の例外には QR の中身が入りうる（ログはホスト名まで。仕様書 7章）
                Log($"写真の処理に失敗：{Path.GetFileName(path)}：{e.GetType().Name}：{e.TargetSite?.Name}");
                Fail(path, manual, unreadable: true);
            }

            int left;
            lock (_gate)
            {
                left = --_pending;
            }

            if (left == 0)
            {
                // 写真の処理の終わりの続きは、処理の呼び出しの上でそのまま走る。その上で返しても、まだ下の呼び出しが
                // 写しや画像を掴んでいて戻らなかった（8K のあと .NET の分が 9〜46 MB 残った）。一度譲って、呼び出しを抜けてから返す
                await Task.Yield();
                ReturnMemory();
                using var self = System.Diagnostics.Process.GetCurrentProcess();
                // .NET の分はヒープの大きさで見る。GC.GetTotalMemory は、メモリを返した直後に負の値を返した
                Log($"メモリ：.NET {GC.GetGCMemoryInfo().HeapSizeBytes / 1_048_576} MB・全体 {self.PrivateMemorySize64 / 1_048_576} MB");
            }
        }
    }

    /// <summary>
    /// ログが書けない（ログのファイルが読み取り専用・権限が無い）ことで、写真の処理を止めない。
    /// 失敗を書くための catch の中でまた投げると、繰り返しごと止まり、以後の写真が黙って読まれなくなる
    /// </summary>
    void Log(string message)
    {
        try
        {
            _log(message);
        }
        catch (Exception)
        {
        }
    }

    void Fail(string path, bool manual, bool unreadable)
    {
        try
        {
            if (manual)
            {
                // 手で選んだ画像は見張りの控えに無い。控えから外す代わりに、読めなかったと知らせる
                _sink.NothingFound(path, unreadable);
            }
            else if (unreadable)
            {
                PhotoFailed?.Invoke(path);
            }
        }
        catch (Exception)
        {
            // 知らせる先の失敗で繰り返しを止めない
        }
    }

    /// <summary>
    /// 画像に使ったメモリを Windows に返す（仕様書 3.3 [決定]）。8K を1枚読むと、.NET は画像の分（約 33 MB）を
    /// 「また使うかもしれない」と持ち続け、待ち受け中の ShotLink だけの分が 19 MB から 51 MB のままになった。
    /// 大きな配列は圧縮しない領域に置かれるので、圧縮を1回だけ指定して回収する。
    /// 続けて撮っている間は次の写真ですぐ使うので、行列が空になったときだけ行う
    /// </summary>
    static void ReturnMemory()
    {
        // 画像の部品（WinRT）は、渡した写しの流れを、後片付け（ファイナライザー）が済むまで握っている。
        // 1回目の回収で片付けを走らせ、済むのを待ってから、圧縮して返す（待たないと 8K の写しが丸ごと残った）
        GC.Collect();
        GC.WaitForPendingFinalizers();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    /// <summary>
    /// 画像を読んで QR を探す。非同期の関数の中に画像を置かない：置くと、終わった処理が次の写真まで画像を掴み続け、
    /// 8K を読んだあと 36 MB が戻らなかった（2026-10-14 に測った）
    /// </summary>
    IReadOnlyList<string>? Read(byte[] data, string path)
    {
        var image = _loader.TryLoad(data, Path.GetFileName(path));
        return image is null ? null : _reader.Read(image).Select(f => f.Text).ToList();
    }

    async Task ProcessAsync(string path, bool manual, CancellationToken cancel)
    {
        var snapshot = await _waiter.WaitAsync(path, cancel, manual ? ManualTimeout : null);
        if (snapshot is null)
        {
            Log($"書き込みが終わらないので読まない：{Path.GetFileName(path)}");
            Fail(path, manual, unreadable: true);
            return;
        }

        var texts = Read(snapshot.Take(), path);
        if (texts is null)
        {
            Log($"画像として読めない：{Path.GetFileName(path)}");
            Fail(path, manual, unreadable: true);
            return;
        }

        var batch = _dispatcher.Decide(texts, _options());
        if (batch.Count == 0 && manual)
        {
            Log($"QR が無い：{Path.GetFileName(path)}");
            Fail(path, manual, unreadable: false);
        }

        foreach (var decision in batch)
        {
            // ログに中身は書かない。URL ならホスト名まで（仕様書 7章）
            Log($"QR：{decision.Action}：{decision.Content.Host ?? "（URL ではない）"}：{Path.GetFileName(path)}");
        }

        if (batch.Count > 0)
        {
            if (batch.Summarized)
            {
                Log($"QR が {batch.Count} 件あったので通知をまとめる：{Path.GetFileName(path)}");
            }

            _sink.Handle(batch, path);
        }
    }
}
