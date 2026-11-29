using System.Text;
using CatClawMusic.Core.Models;

namespace CatClawMusic.Core.Playback;

/// <summary>
/// 队列快照编解码：一行一头 + 制表符分隔字段，字符串里的 \t \n 转义。
/// 与 Android 侧 <c>QueueSnapshotCodec</c> 同一份格式，便于将来跨端恢复队列。
/// </summary>
public static class QueueSnapshotCodec
{
    private const string Header = "catclaw-queue-v1";
    private const string Sep = "\t";

    public static string Encode(PlayQueue.PlayQueueSnapshot snapshot)
    {
        var sb = new StringBuilder();
        sb.Append(Header).Append(Sep).Append(snapshot.CurrentIndex).Append(Sep)
          .Append(snapshot.Mode.ToString()).Append('\n');
        foreach (var s in snapshot.Songs)
        {
            sb.Append(s.Id).Append(Sep)
              .Append(Escape(s.Title)).Append(Sep)
              .Append(Escape(s.Artist)).Append(Sep)
              .Append(Escape(s.Album)).Append(Sep)
              .Append(s.DurationSeconds).Append(Sep)
              .Append(Escape(PersistedPath(s))).Append(Sep)
              .Append(s.Source.ToString()).Append(Sep)
              .Append(Escape(s.CoverArtPath ?? "")).Append(Sep)
              .Append(Escape(s.RemoteId ?? ""))
              .Append('\n');
        }
        return sb.ToString();
    }

    public static PlayQueue.PlayQueueSnapshot Decode(string text)
    {
        var lines = text.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0 || !lines[0].StartsWith(Header, StringComparison.Ordinal))
            return new PlayQueue.PlayQueueSnapshot(Array.Empty<Song>(), -1, PlayMode.ListRepeat);

        var head = lines[0].Split(Sep);
        int currentIndex = head.Length > 1 && int.TryParse(head[1], out int ci) ? ci : -1;
        PlayMode mode = head.Length > 2 && Enum.TryParse(head[2], out PlayMode m) ? m : PlayMode.ListRepeat;

        var songs = new List<Song>();
        foreach (var line in lines.Skip(1))
        {
            var f = line.Split(Sep);
            if (f.Length < 7) continue;
            if (!int.TryParse(f[0], out int id)) continue;
            songs.Add(new Song
            {
                Id = id,
                Title = Unescape(f[1]),
                Artist = Unescape(f[2]),
                Album = Unescape(f[3]),
                DurationSeconds = f.Length > 4 && int.TryParse(f[4], out int d) ? d : 0,
                FilePath = Unescape(f[5]),
                Source = f.Length > 6 && Enum.TryParse(f[6], out SongSource src) ? src : SongSource.Local,
                CoverArtPath = NullIfEmpty(Unescape(f.Length > 7 ? f[7] : "")),
                RemoteId = f.Length > 8 ? NullIfEmpty(Unescape(f[8])) : null,
            });
        }
        return new PlayQueue.PlayQueueSnapshot(songs, currentIndex, mode);
    }

    /// <summary>网易云 CDN 直链带时效，持久化时换成 outer 占位；其它来源原样保存。</summary>
    private static string PersistedPath(Song song)
    {
        if (song.RemoteId is not { } remoteId || !remoteId.StartsWith("netease:", StringComparison.Ordinal))
            return song.FilePath;
        if (!song.FilePath.Contains("music.126.net", StringComparison.Ordinal)) return song.FilePath;
        return $"https://music.163.com/song/media/outer/url?id={remoteId["netease:".Length..]}.mp3";
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n");

    private static string Unescape(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\' && i + 1 < value.Length)
            {
                char n = value[i + 1];
                sb.Append(n switch { '\\' => '\\', 't' => '\t', 'n' => '\n', _ => n });
                i++;
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
