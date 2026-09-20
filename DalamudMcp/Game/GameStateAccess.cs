namespace DalamudMcp.Game;

/// <summary>ゲームスレッドでの読み取りが時間内に終わらなかった。</summary>
public sealed class GameStateTimeoutException(int timeoutMs)
    : Exception($"Reading game state did not complete within {timeoutMs} ms. "
              + "The game may be loading, minimized, or otherwise not ticking.");

/// <summary>
/// ゲーム構造体へのアクセスをフレームスレッドへマーシャリングする唯一の窓口。
///
/// HTTP はワーカースレッドで動くので、そこからゲームを読んではいけない。
/// また、ログイン画面やロード中は Framework が回らないことがあるため、
/// **必ずタイムアウトを付ける**（付けないとリクエストが永久に返らない）。
/// </summary>
public static class GameStateAccess
{
    public const int DefaultTimeoutMs = 2000;

    /// <summary>フレームスレッドで <paramref name="read"/> を実行して結果を返す。</summary>
    public static async Task<T> ReadAsync<T>(Func<T> read, int timeoutMs = DefaultTimeoutMs)
    {
        var task = Svc.Framework.RunOnFrameworkThread(read);
        var finished = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);

        if (finished != task)
        {
            throw new GameStateTimeoutException(timeoutMs);
        }

        return await task.ConfigureAwait(false);
    }
}
