using ShotLink.Core;

namespace ShotLink.Core.Tests.Attack;

public class Ipv6SettingsBoundaryTests
{
    [Theory]
    [InlineData("[2001:db8::1]")]
    [InlineData("https://[2001:db8::1]:8080/path")]
    public void IPv6の許可行を繰り返し正規化しても失わない(string entry)
    {
        var first = new Settings { OpenDirectly = true, OpenOnlyAllowedSites = true, AllowedSites = [entry] }.Normalized();
        Assert.Equal(["2001:db8::1"], first.AllowedSites);
        var second = first.Normalized();
        Assert.True(first.AllowedSites.SequenceEqual(second.AllowedSites),
            $"1回目=[{string.Join(',', first.AllowedSites)}], 2回目=[{string.Join(',', second.AllowedSites)}]");
    }

    [Fact]
    public void IPv6の許可行を保存して読み直しても直接開く決定を維持する()
    {
        // 実行用の bin はこの使い捨て作業ツリーの中。保存先を環境や利用者の設定から取らない。
        var directory = Path.Combine(AppContext.BaseDirectory, "attack-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new JsonFileStore<Settings>(Path.Combine(directory, "settings.json"), () => new());
            var first = new Settings { OpenDirectly = true, OpenOnlyAllowedSites = true, AllowedSites = ["[2001:db8::1]"] }.Normalized();
            Assert.Equal(QrAction.Opened, QrDispatcher.CreateDefault(new FakeClock()).Decide(["https://[2001:db8::1]/"], first.ToDispatchOptions())[0].Action);
            store.Save(first);
            var loaded = store.Load().Normalized();
            var decision = QrDispatcher.CreateDefault(new FakeClock()).Decide(["https://[2001:db8::1]/"], loaded.ToDispatchOptions())[0];
            Assert.True(decision.Action == QrAction.Opened,
                $"保存後の許可行=[{string.Join(',', loaded.AllowedSites)}], Action={decision.Action}, NotAllowed={decision.NotAllowed}");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
