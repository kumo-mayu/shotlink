using System.Text;
using ShotLink.Core;

namespace ShotLink.Core.Tests.Attack;

// パスは文字列としてだけ検査する。ここに書いた場所を開いたり、存在確認したりしない。
public class ManualInputBoundaryTests
{
    // ネットワーク上の場所は受ける（2026-12-04 ユーザー判断。ManualRead.IsSupported の説明）。Codex の試験は「受けない」だったので、決め事に合わせて裏返した
    [Fact]
    public void ネットワーク上の場所の画像は受ける()
    {
        Assert.Equal([@"\\nas.example\share\qr.png"], ManualRead.FromMessage(@"\\nas.example\share\qr.png"));
    }

    [Theory]
    [InlineData(@"\\?\UNC\evil.example\share\qr.png")]
    [InlineData(@"\\.\UNC\evil.example\share\qr.png")]
    [InlineData(@"\\.\pipe\audit.png")]
    [InlineData(@"//./pipe/audit.png")]
    [InlineData(@"\\?\GLOBALROOT\Device\NamedPipe\audit.png")]
    [InlineData(@"C:\audit\container.bin:qr.png")]
    [InlineData(@"C:\audit\photo.png:other.png")]
    public void デバイスと別ストリームを普通の画像として受けない(string path)
    {
        Assert.False(ManualRead.IsSupported(path), $"画像として受け付けた: {path}");
        Assert.Empty(ManualRead.Targets(["--read", path]));
        Assert.Empty(ManualRead.FromMessage(path));
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\t")]
    [InlineData("\u0001")]
    public void Windowsでファイル名に使えない制御文字を受けない(string control)
    {
        var path = "C:\\audit\\a" + control + "b.png";
        Assert.False(ManualRead.IsSupported(path));
        Assert.Empty(ManualRead.Targets(["--read", path]));
        Assert.Empty(ManualRead.FromMessage(path));
    }

    [Theory]
    [InlineData("a.png")]
    [InlineData(@"C:a.png")]
    [InlineData(@"\audit\a.png")]
    [InlineData(@"C:\audit\a.png.exe")]
    [InlineData(@"C:\audit\a.png:x")]
    [InlineData("C:\\audit\\a\0.png")]
    [InlineData("C:\\audit\\a.png ")]
    [InlineData("C:\\audit\\a.png.")]
    public void 相対パスと偽拡張子とNULと末尾の曖昧な文字を起動引数で受けない(string path)
    {
        Assert.False(ManualRead.IsSupported(path));
        Assert.Empty(ManualRead.Targets(["--read", path]));
    }

    [Fact]
    public void 値なしと重複スイッチと百件超を起動引数でも制限する()
    {
        Assert.Empty(ManualRead.Targets(["--read", "--read"]));
        Assert.Equal([@"C:\audit\ok.PNG"], ManualRead.Targets(["--read", "--read", @"C:\audit\ok.PNG", "--read"]));
        var args = Enumerable.Range(0, 301).SelectMany(i => new[] { "--read", $@"C:\audit\{i}.JpEg" }).ToArray();
        Assert.Equal(100, ManualRead.Targets(args).Count);
        Assert.Equal(100, ManualRead.FromMessage(ManualRead.ToMessage(Enumerable.Range(0, 301).Select(i => $@"C:\audit\{i}.WEBP"))).Count);
    }

    [Fact]
    public void 拡張されたローカルパスと長い文字列の検査は例外を漏らさない()
    {
        // \\?\ はデバイスの名前空間と見分けずにまとめて受けない。右クリックのメニューからは普通のパスしか来ない
        Assert.False(ManualRead.IsSupported(@"\\?\C:\audit\photo.PNG"));
        Assert.False(ManualRead.IsSupported("a"));
        var path = "C:\\audit\\" + new string('a', 40000) + ".png";
        Assert.Null(Record.Exception(() => ManualRead.FromMessage(path)));
    }

    [Fact]
    public void 受け口の壊れたUTF8を別のファイル名へ置き換えて受けない()
    {
        // App の受け口は受けたバイト列をそのまま FromMessage(byte[]) に渡す。受け口やファイルには接続しない。
        byte[] bytes = [.. Encoding.UTF8.GetBytes(@"C:\audit\"), 0xff, .. Encoding.UTF8.GetBytes(".png")];
        Assert.Empty(ManualRead.FromMessage(bytes));
        Assert.Equal([@"C:\audit\写真.png"], ManualRead.FromMessage(Encoding.UTF8.GetBytes(@"C:\audit\写真.png")));
    }
}
