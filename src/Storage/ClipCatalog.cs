using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace LoopRecorder.Storage;

internal sealed record RecordingClip(string Path, DateTime Start, TimeSpan Duration)
{
    public DateTime End => Start + Duration;
}

internal sealed class ClipCatalog
{
    private sealed record Entry(long Length, DateTime WriteTimeUtc, RecordingClip Clip);
    private Dictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<RecordingClip> Scan(string directory, string? activeFile)
    {
        var next = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new RecordingStore(directory).ListRecordings())
        {
            var path = file.FullName;
            if (string.Equals(path, activeFile, StringComparison.OrdinalIgnoreCase) || file.Length == 0) continue;
            try
            {
                // Exclude writers even on cache hits, while still allowing automatic cleanup.
                using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (_cache.TryGetValue(path, out var entry) && entry.Length == file.Length &&
                    entry.WriteTimeUtc == file.LastWriteTimeUtc && entry.Clip.Start == file.CreationTime)
                {
                    next[path] = entry;
                    continue;
                }
                var duration = ReadDuration(input);
                if (duration <= TimeSpan.Zero || duration > DateTime.MaxValue - file.CreationTime) continue;
                var clip = new RecordingClip(path, file.CreationTime, duration);
                next[path] = new Entry(file.Length, file.LastWriteTimeUtc, clip);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // An unfinished, corrupt or just-rotated segment must not hide earlier clips.
            }
        }

        _cache = next;
        return next.Values.Select(entry => entry.Clip)
            .OrderBy(clip => clip.Start).ThenBy(clip => clip.Path, StringComparer.Ordinal).ToArray();
    }

    // Skip encoded media using MP4 box lengths, regardless of the position of the movie header.
    private static TimeSpan ReadDuration(FileStream input)
    {
        var root = new Box(0, input.Length);
        var movie = root.Child(input, "moov"u8);
        var track = movie.Child(input, "trak"u8).Child(input, "mdia"u8);
        Span<byte> field = stackalloc byte[32];
        track.Child(input, "hdlr"u8).Read(input, field[..12]);
        if (!field[8..12].SequenceEqual("vide"u8)) throw new InvalidDataException();
        var media = root.Child(input, "mdat"u8);
        if (media.Start == media.End) throw new InvalidDataException();
        movie.Child(input, "mvhd"u8).Read(input, field);
        bool wide = field[0] == 1;
        uint scale = BinaryPrimitives.ReadUInt32BigEndian(field[(wide ? 20 : 12)..]);
        ulong units = wide ? BinaryPrimitives.ReadUInt64BigEndian(field[24..])
                           : BinaryPrimitives.ReadUInt32BigEndian(field[16..]);
        double seconds = (double)units / scale;
        if (field[0] > 1 || scale == 0 || seconds >= TimeSpan.MaxValue.TotalSeconds) throw new InvalidDataException();
        return TimeSpan.FromSeconds(seconds);
    }

    private readonly record struct Box(long Start, long End)
    {
        public void Read(FileStream input, Span<byte> bytes)
        {
            if (End - Start < bytes.Length) throw new InvalidDataException();
            input.Position = Start;
            input.ReadExactly(bytes);
        }

        public Box Child(FileStream input, ReadOnlySpan<byte> type)
        {
            Span<byte> header = stackalloc byte[16];
            for (long offset = Start; offset <= End - 8;)
            {
                input.Position = offset;
                input.ReadExactly(header[..8]);
                long length = BinaryPrimitives.ReadUInt32BigEndian(header);
                int prefix = 8;
                if (length == 1)
                {
                    input.ReadExactly(header[8..]);
                    length = BinaryPrimitives.ReadInt64BigEndian(header[8..]);
                    prefix = 16;
                }
                else if (length == 0) length = End - offset;
                if (length < prefix || length > End - offset) throw new InvalidDataException();
                if (header[4..8].SequenceEqual(type)) return new(offset + prefix, offset + length);
                offset += length;
            }
            throw new InvalidDataException();
        }
    }
}
