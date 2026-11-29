namespace CatClawMusic.Data.Remote;

public sealed record RemoteFile(string Name, string Path, bool IsDirectory, long Size);

public sealed record RemoteTrack(
    string RemoteId,
    string Title,
    string Artist,
    string Album,
    int DurationSeconds,
    string StreamUrl,
    string? CoverArtUrl,
    long SizeBytes,
    int BitrateKbps);
