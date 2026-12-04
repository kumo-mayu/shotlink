using System.Text;
using ShotLink.Core;

namespace ShotLink.Core.Tests.Attack;

public class ManualFilenameDisplayTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 手動の結果のファイル名から追加の不可視文字と改行を除去する(bool unreadable)
    {
        const string name = "C:\\audit\\ex\u202e\u206a\u034f\u115f\u180f\ufe0f\U000e0061\U000e0100ample\r\n\t.png";
        var text = ToastText.NothingFound(name, unreadable);
        foreach (var hidden in new[] { "\u202e", "\u206a", "\u034f", "\u115f", "\u180f", "\ufe0f", "\U000e0061", "\U000e0100", "\r", "\n", "\t" })
            Assert.DoesNotContain(hidden, text.Body, StringComparison.Ordinal);
        Assert.Contains("example", text.Body, StringComparison.Ordinal);
        Assert.True(text.Body.Length <= ToastText.BodyLimit);
    }

    [Fact]
    public void 長いファイル名を省略してもサロゲートを壊さない()
    {
        var photo = "C:\\audit\\" + new string('a', ToastText.BodyLimit - 2) + "\U0001f600.png";
        var body = ToastText.NothingFound(photo, false).Body;
        var strict = new UTF8Encoding(false, true);
        var error = Record.Exception(() => strict.GetBytes(body));
        Assert.True(error is null, $"省略した通知本文が壊れたUTF-16になった: {error?.GetType().Name}");
    }
}
