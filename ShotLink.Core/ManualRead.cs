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
    /// 読んでよいパス。見張りと同じ拡張子の画像だけにする（PhotoWatch.Extensions）。
    /// 今いるフォルダからの相対のパスは、送り手と受け手でフォルダが違うと別のファイルを指すので受けない
    /// </summary>
    public static bool IsSupported(string path) =>
        !string.IsNullOrWhiteSpace(path)
        && !path.Contains('\0')
        && Path.IsPathFullyQualified(path)
        && PhotoWatch.Extensions.Contains(Path.GetExtension(path));
}
