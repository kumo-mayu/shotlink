using System.IO.Pipes;
using System.Text;
using ShotLink.Core;

namespace ShotLink.App;

/// <summary>
/// 1つしか起動しない（仕様書 7章）。2つ目は1つ目に「設定の窓を開いて」と合図して終わる。
/// 画像の右クリックのメニュー（ManualRead）から起こされた2つ目は、読む画像のパスを名前付きパイプで1つ目へ渡して終わる
/// </summary>
sealed class SingleInstance : IDisposable
{
    /// <summary>
    /// 2つ目が1つ目の受け口を待つ長さ。何枚か選んで右クリックすると、Explorer が exe を一度に何個も起こす。
    /// 1つ目が起動したばかりで受け口がまだ無いときも、受け口ができるまで待って渡す
    /// </summary>
    static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    /// <summary>1回に受ける文の上限。パス 100 個（ManualRead.MaxTargets）が収まる長さ。誰でも送れる口なので、上限を置く</summary>
    const int MaxMessageBytes = 64 * 1024;

    /// <summary>受け口を作れなかったときに作り直す間隔。右クリックの2つ目は 10 秒待つので、その間に1回は作り直せる長さ</summary>
    static readonly TimeSpan AcceptRetryInterval = TimeSpan.FromSeconds(5);

    bool _acceptFailed;

    /// <summary>受け口のできごとを書くログ。起動の早い所で受け口を開くので、あとから付ける</summary>
    public Action<string>? Log { get; set; }

    readonly Mutex _mutex;
    readonly EventWaitHandle _signal;
    readonly string _pipeName;
    readonly CancellationTokenSource _stop = new();
    readonly object _gate = new();
    List<string>? _pendingReads = [];
    Action<string>? _onRead;
    RegisteredWaitHandle? _wait;

    SingleInstance(Mutex mutex, EventWaitHandle signal, string pipeName)
    {
        _mutex = mutex;
        _signal = signal;
        _pipeName = pipeName;
    }

    /// <summary>
    /// 1つ目なら持ち主になって返す。2つ目なら、読む画像があれば1つ目へ渡し、無ければ設定の窓を開く合図をして null。
    /// 渡せなかった（1つ目が応えない）ときは handOffFailed が true
    /// </summary>
    public static SingleInstance? TryAcquire(string name, IReadOnlyList<string> readTargets, out bool handOffFailed)
    {
        handOffFailed = false;
        var mutex = new Mutex(initiallyOwned: true, $@"Local\{name}", out var created);
        var signal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Show");
        if (created)
        {
            var instance = new SingleInstance(mutex, signal, PipeName(name));
            // 受け口は画面を組むより前に開く。右クリックで何枚も選ぶと、2つ目以降がすぐ後ろで待っている
            _ = Task.Run(instance.AcceptLoopAsync);
            return instance;
        }

        if (readTargets.Count > 0)
        {
            handOffFailed = !Send(PipeName(name), ManualRead.ToMessage(readTargets));
        }
        else
        {
            signal.Set();
        }

        signal.Dispose();
        mutex.Dispose();
        return null;
    }

    /// <summary>パイプの名前は Local\ のような区切りを持たないので、保存先ごとの名前（AppIdentity.InstanceName）をそのまま使う</summary>
    static string PipeName(string name) => $"{name}.Read";

    /// <summary>2つ目が起動されたときに呼ばれる（裏のスレッドから）</summary>
    public void Listen(Action onSecondLaunch)
    {
        _wait = ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => onSecondLaunch(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>2つ目から読む画像を受けたときに呼ばれる（裏のスレッドから）。呼ぶ前に受けていた分は、ここで続けて渡す</summary>
    public void ListenRead(Action<string> onRead)
    {
        List<string> pending;
        lock (_gate)
        {
            _onRead = onRead;
            pending = _pendingReads ?? [];
            _pendingReads = null;
        }

        foreach (var path in pending)
        {
            onRead(path);
        }
    }

    static bool Send(string pipeName, string message)
    {
        try
        {
            // CurrentUserOnly：同じ名前の口を別のユーザーが先に開いていたら、つながずに失敗する（画像のパスを他人へ渡さない）
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(SendTimeout);
            client.Write(Encoding.UTF8.GetBytes(message));
            client.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                // 口は幾つでも開けるようにし、つながったらすぐ次の口を開く。何枚も選んだときの同時の接続を取りこぼさない
                server = new NamedPipeServerStream(_pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 同じ名前の口をほかのプロセスが先に持っている。あきらめると、相手が手放しても右クリックから読めないままになった
                // （2026-12-04、Codex の点検 #5）。見張りは続け、間を置いて作り直す。ログは最初の1回だけ
                if (!_acceptFailed)
                {
                    _acceptFailed = true;
                    Log?.Invoke($"右クリックの受け口を開けない（作り直し続ける）：{e.GetType().Name}");
                }

                try
                {
                    await Task.Delay(AcceptRetryInterval, _stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            if (_acceptFailed)
            {
                _acceptFailed = false;
                Log?.Invoke("右クリックの受け口を、作り直して開けた（先にほかのプロセスが同じ名前を持っていた）");
            }

            try
            {
                await server.WaitForConnectionAsync(_stop.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
            {
                await server.DisposeAsync();
                if (_stop.IsCancellationRequested)
                {
                    return;
                }

                continue;
            }

            _ = Task.Run(() => ReceiveAsync(server));
        }
    }

    async Task ReceiveAsync(NamedPipeServerStream server)
    {
        await using (server)
        {
            // 送り手は書いたらすぐ閉じる。閉じない相手を待ち続けないよう、時間を切る
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var buffer = new MemoryStream();
            var chunk = new byte[4096];
            try
            {
                int read;
                while ((read = await server.ReadAsync(chunk, timeout.Token)) > 0)
                {
                    if (buffer.Length + read > MaxMessageBytes)
                    {
                        return;
                    }

                    buffer.Write(chunk, 0, read);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException)
            {
                return;
            }

            foreach (var path in ManualRead.FromMessage(buffer.ToArray()))
            {
                Deliver(path);
            }
        }
    }

    void Deliver(string path)
    {
        Action<string>? onRead;
        lock (_gate)
        {
            onRead = _onRead;
            if (onRead is null)
            {
                _pendingReads?.Add(path);
                return;
            }
        }

        onRead(path);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _wait?.Unregister(null);
        _signal.Dispose();
        _mutex.ReleaseMutex();
        _mutex.Dispose();
    }
}
