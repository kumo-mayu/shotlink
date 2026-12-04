using Microsoft.Win32;
using ShotLink.Core;

namespace ShotLink.App;

/// <summary>
/// 画像の右クリックのメニューに「ShotLink で QR コードを読む」を出す（仕様書 7章、2026-12-04 ユーザー判断：設定で ON にしたときだけ）。
/// HKCU の SystemFileAssociations に拡張子ごとの動詞を書く。管理者の権限は要らない。
/// Windows 11 の新しいメニューに直接出すにはパッケージ（署名した MSIX など）が要るので、「その他のオプションを確認」の中に出る
/// （https://learn.microsoft.com/windows/apps/get-started/best-practices#user-experience-ux）
/// </summary>
sealed class ImageMenuRegistration(bool allowed)
{
    const string VerbName = "ShotLink.Read";
    public const string Label = "ShotLink で QR コードを読む";

    /// <summary>試しの起動（SHOTLINK_HOME あり）では触らない。登録は exe の場所を指すので、本物の登録を開発用の exe で上書きしてしまう</summary>
    public bool Allowed => allowed;

    static string KeyFor(string extension) => $@"Software\Classes\SystemFileAssociations\{extension}\shell\{VerbName}";

    public bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyFor(".png") + @"\command");
        return key?.GetValue(null) is string;
    }

    public void Set(bool enabled)
    {
        if (!allowed)
        {
            return;
        }

        foreach (var extension in PhotoWatch.Extensions)
        {
            if (enabled)
            {
                Write(extension);
            }
            else
            {
                Registry.CurrentUser.DeleteSubKeyTree(KeyFor(extension), throwOnMissingSubKey: false);
            }
        }
    }

    /// <summary>exe を別の場所へ移したあと、登録が古い場所を指していたら直す（StartupRegistration.Refresh と同じ）</summary>
    public void Refresh()
    {
        if (!allowed)
        {
            return;
        }

        foreach (var extension in PhotoWatch.Extensions)
        {
            using var key = Registry.CurrentUser.OpenSubKey(KeyFor(extension) + @"\command");
            if (key?.GetValue(null) is string current && current != Command)
            {
                Write(extension);
            }
        }
    }

    static void Write(string extension)
    {
        using var verb = Registry.CurrentUser.CreateSubKey(KeyFor(extension));
        verb.SetValue(null, Label);
        verb.SetValue("Icon", $"\"{Environment.ProcessPath}\",0");
        using var command = verb.CreateSubKey("command");
        command.SetValue(null, Command);
    }

    /// <summary>Explorer は選んだファイルごとにこれを起こす。パスは %1 に入り、引用符で囲むので空白を含んでも1つの引数になる</summary>
    static string Command => $"\"{Environment.ProcessPath}\" {ManualRead.Argument} \"%1\"";
}
