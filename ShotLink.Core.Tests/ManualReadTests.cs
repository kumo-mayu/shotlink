using ShotLink.Core;

namespace ShotLink.Core.Tests;

public class ManualReadTests
{
    [Fact]
    public void 起動の引数から読む画像を取り出す()
    {
        string[] args = ["--read", @"C:\a\1.png", "--startup", "--read", @"D:\b\2.JPG"];
        Assert.Equal([@"C:\a\1.png", @"D:\b\2.JPG"], ManualRead.Targets(args));
    }

    [Theory]
    [InlineData(@"C:\a\1.gif")]
    [InlineData(@"C:\a\1.exe")]
    [InlineData(@"C:\a\noext")]
    [InlineData(@"1.png")]
    [InlineData(@"..\1.png")]
    [InlineData(@"C:1.png")]
    [InlineData("")]
    public void 画像でない物と相対のパスは受けない(string path)
    {
        Assert.Empty(ManualRead.Targets(["--read", path]));
        Assert.Empty(ManualRead.FromMessage(path));
    }

    [Fact]
    public void 読む画像が無い引数は空()
    {
        Assert.Empty(ManualRead.Targets([]));
        Assert.Empty(ManualRead.Targets(["--startup"]));
        Assert.Empty(ManualRead.Targets(["--read"]));
    }

    [Fact]
    public void 受け口の文は送った形に戻る()
    {
        string[] paths = [@"C:\a\1.png", @"\\server\share\2.webp", @"D:\写真\3.jpeg"];
        Assert.Equal(paths, ManualRead.FromMessage(ManualRead.ToMessage(paths)));
    }

    [Fact]
    public void 受け口で多すぎる分は捨てる()
    {
        var paths = Enumerable.Range(0, ManualRead.MaxTargets + 50).Select(i => $@"C:\a\{i}.png");
        Assert.Equal(ManualRead.MaxTargets, ManualRead.FromMessage(ManualRead.ToMessage(paths)).Count);
    }
}
