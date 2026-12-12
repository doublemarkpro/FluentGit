namespace FluentGit.Core;

// Always compare bytes on disk. In particular, a .hex file includes its address and checksum records.
public sealed class BinaryDifference
{
    public const int MaxBytes = 32 * 1024 * 1024;
    public const int RowBytes = 16;
    private readonly byte[] before, after;
    private readonly System.Collections.BitArray changes;
    public int LeftLength => before.Length;
    public int RightLength => after.Length;
    public int Rows => changes.Length;
    public int ChangedBytes { get; }
    public int FirstChange { get; } = -1;
    public int LastChange { get; } = -1;

    private BinaryDifference(byte[] left, byte[] right, CancellationToken token)
    {
        before = left; after = right;
        int length = Math.Max(left.Length, right.Length);
        if (length > MaxBytes) throw TooLarge();
        changes = new((length + RowBytes - 1) / RowBytes);
        for (int i = 0; i < length; i++)
        {
            if ((i & 65535) == 0) token.ThrowIfCancellationRequested();
            if (i < before.Length && i < after.Length && before[i] == after[i]) continue;
            if (FirstChange < 0) FirstChange = i;
            LastChange = i;
            ChangedBytes++;
            changes[i / RowBytes] = true;
        }
    }

    public bool Differs(int row) => changes[row];

    public int Move(int row, bool forward)
    {
        for (int next = row + (forward ? 1 : -1); next >= 0 && next < Rows; next += forward ? 1 : -1)
            if (changes[next]) return next;
        return row;
    }

    public string Hex(int row, bool right)
    {
        var file = right ? after : before;
        var offset = checked(row * RowBytes);
        if (offset >= file.Length) return "";
        return BitConverter.ToString(file, offset, Math.Min(RowBytes, file.Length - offset)).Replace('-', ' ');
    }

    public string Mask(int row)
    {
        var result = new char[RowBytes * 3 - 1];
        Array.Fill(result, ' ');
        for (int i = 0; i < RowBytes; i++)
        {
            var offset = checked(row * RowBytes + i);
            if ((offset >= before.Length && offset >= after.Length) ||
                (offset < before.Length && offset < after.Length && before[offset] == after[offset])) continue;
            result[i * 3] = result[i * 3 + 1] = '^';
        }
        return new(result);
    }

    public static Task<BinaryDifference> CompareAsync(byte[] left, byte[] right, CancellationToken token = default) =>
        Task.Run(() => new BinaryDifference(left, right, token), token);

    public static async Task<BinaryDifference> ReadAsync(string left, string right, CancellationToken token = default)
    {
        async Task<byte[]> Read(string file)
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > MaxBytes) throw TooLarge();
            var bytes = new byte[stream.Length];
            await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
            return bytes;
        }
        var pair = await Task.WhenAll(Read(left), Read(right)).ConfigureAwait(false);
        return await CompareAsync(pair[0], pair[1], token).ConfigureAwait(false);
    }

    private static IOException TooLarge() => new(L.Text("十六进制对比支持每个文件最多 32 MB。"));
}
