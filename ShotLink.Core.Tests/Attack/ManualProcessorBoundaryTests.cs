using System.Buffers.Binary;
using System.IO.Compression;
using ShotLink.Core;
using ShotLink.Fixtures;

namespace ShotLink.Core.Tests.Attack;

public class ManualProcessorBoundaryTests
{
    sealed class Probe : IFileProbe
    {
        public Action<string>? Checking { get; init; }
        public FileCheck Check(string path)
        {
            Checking?.Invoke(path);
            return path.Contains("locked", StringComparison.Ordinal)
                ? new(null, FileEnding.Incomplete) : new(20, FileEnding.Complete);
        }
        public byte[] ReadAll(string path) => new byte[20];
    }

    sealed class Loader(Func<string, GrayImage?> load) : IImageLoader
    {
        public GrayImage? TryLoad(byte[] data, string name) => load(name);
    }

    // 決定と知らせる要求だけを記録する。アプリの実行側には渡さない。
    sealed class Sink : IQrSink
    {
        public List<(string Photo, bool Unreadable)> Missing { get; } = [];
        public List<(string Photo, QrBatch Batch)> Batches { get; } = [];
        public bool ThrowMissing { get; init; }
        public void Handle(QrBatch batch, string photo) => Batches.Add((photo, batch));
        public void NothingFound(string photo, bool unreadable)
        {
            Missing.Add((photo, unreadable));
            if (ThrowMissing) throw new InvalidOperationException("試験用の通知失敗");
        }
    }

    static PhotoProcessor Create(Probe probe, Loader loader, Sink sink,
        Func<TimeSpan, CancellationToken, Task>? delay = null, Action<string>? log = null) => new(
            new FileReadyWaiter(probe, delay ?? ((_, _) => Task.CompletedTask)), loader, new QrReader(),
            QrDispatcher.CreateDefault(new FakeClock()), () => new(true, true, AllowedSites: ["example.com"]), sink, log ?? (_ => { }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 読み込み例外と通知例外でも手動の失敗要求は一回で見張りの控えに触れない(bool throwMissing)
    {
        var sink = new Sink { ThrowMissing = throwMissing };
        var logs = new List<string>();
        var good = Scene("https://example.com/");
        await using var processor = Create(new Probe(), new Loader(name => name == "throw.png"
            ? throw new InvalidDataException("secret-from-qr") : name == "null.png" ? null : good), sink, log: logs.Add);
        var failed = new List<string>();
        processor.PhotoFailed += failed.Add;
        processor.Enqueue("throw.png", manual: true);
        processor.Enqueue("null.png", manual: true);
        processor.Enqueue("locked.png", manual: true);
        processor.Enqueue("good.png");
        await processor.CompleteAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(new[] { ("throw.png", true), ("null.png", true), ("locked.png", true) }, sink.Missing);
        Assert.Empty(failed);
        Assert.Single(sink.Batches);
        Assert.Equal(QrAction.Opened, sink.Batches[0].Batch[0].Action);
        Assert.DoesNotContain(logs, line => line.Contains("secret-from-qr", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 手動と見張りが交互でもPNG内の順序と許可と抑制とまとめを共用する()
    {
        var sink = new Sink();
        var three = RoundTrip(Scene("https://example.com/A", "https://evil.example/", "https://example.com/B"));
        var four = RoundTrip(Scene("https://example.com/C", "https://example.com/D", "https://example.com/E", "https://example.com/F"));
        await using var processor = Create(new Probe(), new Loader(name => name == "four.png" ? four : three), sink);
        processor.Enqueue("manual.png", manual: true);
        processor.Enqueue("watch.png");
        processor.Enqueue("four.png", manual: true);
        await processor.CompleteAsync().WaitAsync(TimeSpan.FromSeconds(10));
        // 見張りの写真は手で読む画像より先に読む（2026-12-04、点検 #4 の直し）ので、写真の順は決めない。
        // 同じ写った物の manual.png と watch.png のどちらが先でも、A と B は合わせて1回ずつだけ開く
        Assert.Equal(new[] { "four.png", "manual.png", "watch.png" }, sink.Batches.Select(x => x.Photo).Order(StringComparer.Ordinal));
        var same = sink.Batches.Where(x => x.Photo is "manual.png" or "watch.png").SelectMany(x => x.Batch).ToList();
        Assert.Equal(new[] { "https://example.com/A", "https://example.com/B" },
            same.Where(x => x.Action == QrAction.Opened).Select(x => x.Content.Text).Order(StringComparer.Ordinal));
        Assert.All(same.Where(x => x.Content.Host == "evil.example"), x => Assert.True(x.NotAllowed));
        Assert.Equal(2, same.Count(x => x.OpenedRecently));
        var fourBatch = sink.Batches.Single(x => x.Photo == "four.png").Batch;
        Assert.True(fourBatch.Summarized);
        Assert.Equal(4, fourBatch.Count);
        Assert.DoesNotContain(fourBatch, x => x.Action == QrAction.Opened);
        Assert.Empty(sink.Missing);
    }

    [Fact]
    public async Task QRなし三百件でも各一回だけ知らせて次の見張りへ進む()
    {
        var sink = new Sink();
        var blank = new GrayImage(40, 40, Enumerable.Repeat((byte)255, 1600).ToArray());
        var good = Scene("https://example.com/");
        await using var processor = Create(new Probe(), new Loader(name => name == "watch.png" ? good : blank), sink);
        var failed = new List<string>();
        processor.PhotoFailed += failed.Add;
        for (var i = 0; i < 300; i++) processor.Enqueue($"blank-{i}.png", manual: true);
        processor.Enqueue("watch.png");
        await processor.CompleteAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(300, sink.Missing.Count);
        Assert.Equal(300, sink.Missing.Distinct().Count());
        Assert.All(sink.Missing, x => Assert.False(x.Unreadable));
        Assert.Empty(failed);
        Assert.Single(sink.Batches);
    }

    [Fact]
    public async Task 壊れた手動画像の連投が見張りを一分以上後回しにしない()
    {
        // 実時間を待たず、書き終わりを待つ時間だけを数える。
        // 1分は公平性を点検する試験の上限で、アプリの応答時間の仕様値ではない。
        var elapsed = TimeSpan.Zero;
        TimeSpan? watchStarted = null;
        var sink = new Sink();
        var good = Scene("https://example.com/");
        var probe = new Probe { Checking = path => { if (path == "watch.png") watchStarted ??= elapsed; } };
        await using var processor = Create(probe, new Loader(_ => good), sink,
            (duration, _) => { elapsed += duration; return Task.CompletedTask; });
        for (var i = 0; i < 300; i++) processor.Enqueue($"locked-{i}.png", manual: true);
        processor.Enqueue("watch.png");
        await processor.CompleteAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(sink.Batches);
        Assert.Equal(300, sink.Missing.Count);
        Assert.True(watchStarted < TimeSpan.FromMinutes(1), $"見張りの最初の検査まで {watchStarted?.TotalSeconds} 秒（待ち時間の合計）");
    }

    [Fact]
    public void PNGで読んだ三つの同じ行き先も一度だけ開く()
    {
        var found = new QrReader().Read(RoundTrip(Scene("https://example.com/", "https://example.com./", "https://example.com/#")));
        Assert.Equal(3, found.Count);
        var batch = QrDispatcher.CreateDefault(new FakeClock()).Decide(found.Select(x => x.Text), new(true, true));
        Assert.False(batch.Summarized);
        Assert.True(batch.Count(x => x.Action == QrAction.Opened) == 1,
            $"同じ行き先を {batch.Count(x => x.Action == QrAction.Opened)} 件 Opened と決定");
    }

    static GrayImage Scene(params string[] texts)
    {
        var scene = new SceneBuilder(2000, 500, 1204);
        for (var i = 0; i < texts.Length; i++) scene.Place(new(texts[i], 250 + i * 500, 250, 240));
        return scene.Build();
    }

    // 素材生成器の Gray8・フィルタ0の PNG だけを読む。OS の画像部品には渡さない。
    static GrayImage RoundTrip(GrayImage image)
    {
        using var output = new MemoryStream();
        PngWriter.Write(output, image);
        var png = output.ToArray();
        Assert.Equal(FileEnding.Complete, ImageIntegrity.Verify(png));
        using var compressed = new MemoryStream();
        for (var offset = 8; offset < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            if (png.AsSpan(offset + 4, 4).SequenceEqual("IDAT"u8)) compressed.Write(png, offset + 8, length);
            offset += length + 12;
        }
        compressed.Position = 0;
        using var zip = new ZLibStream(compressed, CompressionMode.Decompress);
        var pixels = new byte[image.Width * image.Height];
        for (var y = 0; y < image.Height; y++)
        {
            Assert.Equal(0, zip.ReadByte());
            zip.ReadExactly(pixels.AsSpan(y * image.Width, image.Width));
        }
        Assert.Equal(-1, zip.ReadByte());
        return new(image.Width, image.Height, pixels);
    }
}
