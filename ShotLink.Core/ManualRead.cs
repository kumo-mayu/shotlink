using System.Text;

namespace ShotLink.Core;

/// <summary>
/// 画像の右クリックのメニューから、手で選んだ画像を読む（仕様書 7章、2026-12-04 ユーザー判断）。
/// Explorer は選んだファイルごとに <c>ShotLink.exe --read "パス"</c> を起こす。動いている ShotLink があれば、そちらへパスを渡す
/// </summary>
public static class ManualRead
{
    public const string Argument = "--read";

    /// <summary>
    /// 1回に受け取るパスの数の上限。Explorer は 16 個以上選ぶと、このメニューを出さない（既定の MultiSelectModel）。
    /// 受け口へは誰でも（同じユーザーの別のソフトでも）送れるので、多すぎる分は捨てる
    /// </summary>
    public const int MaxTargets = 100;

    /// <summary>起動の引数から、手で読む画像のパスを取り出す。<c>--read</c> の後ろの1つずつ。読めない物は外す</summary>
    public static IReadOnlyList<string> Targets(IReadOnlyList<string> args)
    {
        var targets = new List<string>();
        for (var i = 0; i + 1 < args.Count && targets.Count < MaxTargets; i++)
        {
            if (args[i] == Argument && IsSupported(args[i + 1]))
            {
                targets.Add(args[++i]);
            }
        }

        return targets;
    }

    /// <summary>受け口へ送る形。パスには改行が入らないので、1行に1つ</summary>
    public static string ToMessage(IEnumerable<string> paths) => string.Join('\n', paths);

    /// <summary>受け口で受けた文を、読む画像のパスに戻す。読めない物は外す</summary>
    public static IReadOnlyList<string> FromMessage(string message) =>
        message.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsSupported).Take(MaxTargets).ToList();

    /// <summary>
    /// 受け口で受けたバイト列を、読む画像のパスに戻す。UTF-8 として壊れていたら、文ごと捨てる。
    /// 置き換えて読むと、壊れたバイトが U+FFFD になり、送り手の意図しない別のファイル名として受けた（2026-12-04、Codex の点検）
    /// </summary>
    public static IReadOnlyList<string> FromMessage(byte[] message)
    {
        try
        {
            return FromMessage(StrictUtf8.GetString(message));
        }
        catch (DecoderFallbackException)
        {
            return [];
        }
    }

    static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// 読んでよいパス。見張りと同じ拡張子の画像だけにする（PhotoWatch.Extensions）。
    /// 今いるフォルダからの相対のパスは、送り手と受け手でフォルダが違うと別のファイルを指すので受けない。
    /// ネットワーク上の場所（\\server\share）は受ける（2026-12-04 ユーザー判断。見張りでも選べるので、右クリックでも読める方が自然。
    /// 受け口へ送れるのは同じユーザーのプロセスだけで、そのプロセスは自分でも同じ所へアクセスできる）
    /// </summary>
    public static bool IsSupported(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl))
        {
            return false;
        }

        // Windows は / も区切りとして読むので、そろえてから見る
        var p = path.Replace('/', '\\');

        // \\.\ と \\?\ はデバイスの名前空間（\\.\pipe\x.png など）。読み取りが戻らず、写真の処理ごと止まりうる（2026-12-04、Codex の点検）。
        // 右クリックのメニューからは、普通のパスしか来ない
        if (p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return false;
        }

        // ドライブの後ろの : は別のストリーム（a.png:x.png）。画像のファイルそのものではない
        if (p.Length > 2 && p.IndexOf(':', 2) >= 0)
        {
            return false;
        }

        return Path.IsPathFullyQualified(p) && PhotoWatch.Extensions.Contains(Path.GetExtension(p));
    }
}
