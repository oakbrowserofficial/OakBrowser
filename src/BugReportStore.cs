namespace OakBB;

internal static class BugReportStore
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromHours(12);

    public static TimeSpan TimeUntilNext(string directory, DateTimeOffset now)
    {
        if (!Directory.Exists(directory)) return TimeSpan.Zero;
        string marker = Path.Combine(directory, ".last-submission");
        using var limit = File.Exists(marker)
            ? new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
            : null;
        return GetRemaining(directory, ReadTimestamp(limit), now);
    }

    private static long ReadTimestamp(Stream? stream)
    {
        Span<byte> timestamp = stackalloc byte[sizeof(long)];
        return stream?.Read(timestamp) == timestamp.Length ? BitConverter.ToInt64(timestamp) : 0;
    }

    private static TimeSpan GetRemaining(string directory, long storedTicks, DateTimeOffset now)
    {
        // Legacy reports and reports saved before an interrupted marker write
        // can also establish the last submission time.
        long lastTicks = Directory.EnumerateFiles(directory, "bug-*.txt")
            .Select(path => File.GetCreationTimeUtc(path).Ticks)
            .Append(storedTicks)
            .Max();
        long elapsedTicks = now.UtcTicks - Math.Min(now.UtcTicks, Math.Max(0, lastTicks));
        return elapsedTicks < Cooldown.Ticks ? Cooldown - TimeSpan.FromTicks(elapsedTicks) : TimeSpan.Zero;
    }

    /// <returns>Time until the next report, or zero after saving successfully.</returns>
    public static TimeSpan Save(string directory, string text, string version, DateTimeOffset now)
    {
        Directory.CreateDirectory(directory);
        using var limit = new FileStream(Path.Combine(directory, ".last-submission"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        TimeSpan remaining = GetRemaining(directory, ReadTimestamp(limit), now);
        if (remaining > TimeSpan.Zero) return remaining;

        string path = Path.Combine(directory, $"bug-{now:yyyy-MM-dd-HH-mm-ss}.txt");
        string temp = Path.Combine(directory, $".bug-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, $"{version}\nSubmitted: {now:F}\n\n{text}\n");
            File.Move(temp, path);
        }
        finally
        {
            File.Delete(temp);
        }

        // The report is already saved, and its creation time covers a failed marker write.
        try
        {
            Span<byte> timestamp = stackalloc byte[sizeof(long)];
            BitConverter.TryWriteBytes(timestamp, now.UtcTicks);
            limit.Position = 0;
            limit.Write(timestamp);
            limit.SetLength(timestamp.Length);
            limit.Flush(flushToDisk: true);
        }
        catch (IOException) { }
        return TimeSpan.Zero;
    }
}
