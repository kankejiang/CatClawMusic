using CatClawMusic.Data.Db;

namespace CatClawMusic.Data.Batch;

/// <summary>
/// 批量封面写盘后的曲库辅助回写。
/// 标签字段同步已统一收敛到 <see cref="CatClawMusic.Data.Library.TagSyncService"/>（含艺人/专辑复用），
/// 这里只保留「封面应用内路径」这一件事，避免同一份同步逻辑维护两套。
/// </summary>
internal static class BatchSongSync
{
    /// <summary>回写应用内封面路径；返回 false 表示曲库里没有该歌曲（调用方按失败处理）。</summary>
    public static bool UpdateCoverPath(CatClawDatabase db, int songId, string coverPath)
    {
        try
        {
            db.EnsureInitializedAsync().GetAwaiter().GetResult();
            using var connection = db.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE Songs SET CoverArtPath = $path, DateModified = $now WHERE Id = $id";
            cmd.Parameters.AddWithValue("$path", coverPath);
            cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            cmd.Parameters.AddWithValue("$id", songId);
            return cmd.ExecuteNonQuery() > 0;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
