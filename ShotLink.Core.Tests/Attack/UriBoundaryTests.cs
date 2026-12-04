using ShotLink.Core;

namespace ShotLink.Core.Tests.Attack;

public class UriBoundaryTests
{
    [Theory]
    [InlineData("https://example.com/", "https://example.com./")]
    [InlineData("https://example.com/", "https://example.com/#")]
    public void 同じ行き先の空の区切りと末尾ドットで60秒の抑制を抜けない(string first, string second)
    {
        var dispatcher = QrDispatcher.CreateDefault(new FakeClock());
        var options = new DispatchOptions(true, true);
        Assert.Equal(QrAction.Opened, dispatcher.Decide([first], options)[0].Action);
        var next = dispatcher.Decide([second], options)[0];
        Assert.True(next.Action != QrAction.Opened && next.OpenedRecently,
            $"同一時計で再び {next.Action}: {next.Content.Url?.AbsoluteUri}");
    }

    [Theory]
    [InlineData("http://０xc0000201/")]
    [InlineData("http://１９２。０。２。１/")]
    public void IDN変換後に数値アドレスとして再解釈されるホストをそのまま表示しない(string text)
    {
        var content = QrClassifier.Classify(text);
        if (content.Kind == QrKind.Text) return;
        var ascii = new UriBuilder(content.Url!) { Host = content.Host! }.Uri;
        Assert.True(content.Host == ascii.IdnHost,
            $"表示={content.Host}, IDN変換後の再解釈={ascii.IdnHost}, 渡すURL={content.Url!.AbsoluteUri}");
    }

    [Theory]
    [InlineData("https://example.com/a/%2e%2e/b", "https://example.com/b")]
    [InlineData("https://example.com:0443/A", "HTTPS://EXAMPLE.COM/%41")]
    [InlineData("https://example.com/a\\..\\b", "https://example.com/b")]
    public void 修正済みの正規化を符号化ドットとポートの別表記でも保つ(string first, string second)
    {
        var dispatcher = QrDispatcher.CreateDefault(new FakeClock());
        var options = new DispatchOptions(true, true, AllowedSites: ["example.com"]);
        Assert.Equal(QrAction.Opened, dispatcher.Decide([first], options)[0].Action);
        Assert.True(dispatcher.Decide([second], options)[0].OpenedRecently);
    }

    [Theory]
    [InlineData("https://a\u037eb.example/")]
    [InlineData("https://a\u1fefb.example/")]
    [InlineData("https://a\u061cb.example/")]
    [InlineData("https://a\u200cb.example/")]
    public void 不正IDNの修正が隣の正常QRと許可判定を止めない(string text)
    {
        var settings = new Settings { OpenDirectly = true, OpenOnlyAllowedSites = true, AllowedSites = [text, "example.com"] }.Normalized();
        Assert.Equal(settings.AllowedSites, settings.Normalized().AllowedSites);
        var batch = QrDispatcher.CreateDefault(new FakeClock()).Decide([text, "https://example.com/"], settings.ToDispatchOptions());
        Assert.Equal(QrAction.NotifyToCopy, batch[0].Action);
        Assert.Equal(QrAction.Opened, batch[1].Action);
    }
}
