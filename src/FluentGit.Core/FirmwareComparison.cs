namespace FluentGit.Core;

public readonly record struct FirmwareRange(uint Start, int Length)
{
    public uint Last => Start + (uint)(Length - 1);
}

public sealed class FirmwareComparison
{
    public FirmwareImage Left { get; }
    public FirmwareImage Right { get; }
    public int ChangedBytes { get; private set; }
    public int RangeCount { get; private set; }
    public uint FirstAddress => Math.Min(Left.FirstAddress ?? uint.MaxValue, Right.FirstAddress ?? uint.MaxValue);
    public uint LastAddress => Math.Max(Left.LastAddress ?? 0, Right.LastAddress ?? 0);

    // Alternating bytes can produce 16 million ranges. Encode gaps and sizes
    // with an absolute address every 128 entries for bounded random access.
    private const int Group = 128;
    private readonly List<int> offsets = [];
    private readonly byte[] ranges;
    private FirmwareComparison(FirmwareImage left, FirmwareImage right, CancellationToken token)
    {
        Left = left;
        Right = right;
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        long start = -1, end = 0, previous = 0;
        void Flush()
        {
            if (start < 0) return;
            if (RangeCount % Group == 0)
            {
                offsets.Add((int)bytes.Length);
                writer.Write((uint)start);
            }
            else writer.Write7BitEncodedInt(unchecked((int)(start - previous)));
            writer.Write7BitEncodedInt((int)(end - start));
            previous = end;
            RangeCount++;
        }
        void Change(long address, int count)
        {
            if (start < 0 || address != end)
            {
                Flush();
                start = address;
            }
            end = address + count;
            ChangedBytes += count;
        }

        int li = 0, ri = 0;
        long cursor = FirstAddress;
        while (li < left.Blocks.Count || ri < right.Blocks.Count)
        {
            token.ThrowIfCancellationRequested();
            var a = li < left.Blocks.Count ? left.Blocks[li] : new FirmwareImage.Block(long.MaxValue, 0, 0);
            var b = ri < right.Blocks.Count ? right.Blocks[ri] : new FirmwareImage.Block(long.MaxValue, 0, 0);
            cursor = Math.Max(cursor, Math.Min(a.Start, b.Start));
            bool hasA = a.Start <= cursor, hasB = b.Start <= cursor;
            long next = Math.Min(hasA ? a.End : a.Start, hasB ? b.End : b.Start);
            int length = checked((int)(next - cursor));
            if (!hasA || !hasB) Change(cursor, length);
            else
            {
                var before = left.Bytes(a, cursor, length);
                var after = right.Bytes(b, cursor, length);
                for (int j = 0; j < length; j++)
                {
                    if ((j & 65535) == 0) token.ThrowIfCancellationRequested();
                    if (before[j] != after[j]) Change(cursor + j, 1);
                }
            }
            if (a.End == next) li++;
            if (b.End == next) ri++;
            cursor = next;
        }
        Flush();
        ranges = bytes.GetBuffer();
    }

    public FirmwareRange RangeAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, RangeCount);
        using var stream = new MemoryStream(ranges, writable: false) { Position = offsets[index / Group] };
        using var reader = new BinaryReader(stream);
        uint address = reader.ReadUInt32();
        int length = reader.Read7BitEncodedInt();
        for (int i = 0; i < index % Group; i++)
        {
            address += (uint)length + unchecked((uint)reader.Read7BitEncodedInt());
            length = reader.Read7BitEncodedInt();
        }
        return new(address, length);
    }

    // The first range containing or following the address. RangeCount means past the last.
    public int FindRange(uint address)
    {
        int lo = 0, hi = RangeCount;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (RangeAt(mid).Last < address) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public static Task<FirmwareComparison> ReadAsync(FirmwareInput left, FirmwareInput right, CancellationToken token = default)
        => Task.Run(async () =>
        {
            var first = await FirmwareImage.ReadAsync(left, token).ConfigureAwait(false);
            var second = await FirmwareImage.ReadAsync(right, token).ConfigureAwait(false);
            return new FirmwareComparison(first, second, token);
        }, token);
}
