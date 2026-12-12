using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;

namespace FluentGit.Core;

public enum FirmwareFormat { Auto, Binary, IntelHex }

public sealed record FirmwareInput(string Path, FirmwareFormat Format = FirmwareFormat.Auto, uint Offset = 0)
{
    public static uint ParseAddress(string text)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) text = text[2..];
        if (text.Length is < 1 or > 8 || !uint.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            throw new InvalidDataException(L.Text("地址应为 1 至 8 位十六进制数，例如 08000000。"));
        return value;
    }
}

// Retain blocks in address order rather than reserving the address space between them.
// End is exclusive and can be one past FFFFFFFF.
public sealed class FirmwareImage
{
    internal readonly record struct Block(long Start, int Index, int Length)
    {
        public long End => Start + Length;
    }

    private readonly byte[] data;
    internal IReadOnlyList<Block> Blocks { get; }
    public int Length { get; }
    public FirmwareFormat Format { get; }
    public uint? EntryPoint { get; }
    public uint? FirstAddress => Blocks.Count == 0 ? null : (uint)Blocks[0].Start;
    public uint? LastAddress => Blocks.Count == 0 ? null : (uint)(Blocks[^1].End - 1);

    private FirmwareImage(byte[] data, int length, IReadOnlyList<Block> blocks, FirmwareFormat format, uint? entryPoint)
    {
        this.data = data;
        Length = length;
        Blocks = blocks;
        Format = format;
        EntryPoint = entryPoint;
    }

    internal ReadOnlySpan<byte> Bytes(Block block, long from, int length) =>
        data.AsSpan(block.Index + (int)(from - block.Start), length);

    public byte? ByteAt(uint address)
    {
        int low = 0, high = Blocks.Count - 1;
        while (low <= high)
        {
            int mid = (low + high) / 2;
            var block = Blocks[mid];
            if (address < block.Start) high = mid - 1;
            else if (address >= block.End) low = mid + 1;
            else return data[block.Index + (int)(address - block.Start)];
        }
        return null;
    }

    internal static async Task<FirmwareImage> ReadAsync(FirmwareInput input, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(input.Path))
            throw new InvalidDataException(L.Text("请先选择两个文件。"));
        await using var file = new FileStream(input.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length > BinaryDifference.MaxBytes)
            throw new InvalidDataException(L.Text("十六进制对比支持每个文件最多 32 MB。"));
        var buffer = new byte[file.Length];
        await file.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
        var format = input.Format;
        if (format == FirmwareFormat.Auto)
            format = Path.GetExtension(input.Path).ToLowerInvariant() is ".hex" or ".ihx" or ".ihex" or ".h86"
                ? FirmwareFormat.IntelHex : FirmwareFormat.Binary;
        if (format == FirmwareFormat.IntelHex) return ParseIntelHex(buffer, input.Offset, token);
        if (format != FirmwareFormat.Binary) throw new ArgumentOutOfRangeException(nameof(input));
        if ((long)input.Offset + buffer.Length > 1L << 32)
            throw new InvalidDataException(L.Text("偏移后超出 32 位地址范围。"));
        return new(buffer, buffer.Length, buffer.Length == 0 ? [] : [new(input.Offset, 0, buffer.Length)], format, null);
    }

    private static FirmwareImage ParseIntelHex(byte[] buffer, uint offset, CancellationToken token)
    {
        var blocks = new List<Block>();
        ReadOnlySpan<byte> input = buffer;
        if (input.StartsWith([ (byte)0xef, (byte)0xbb, (byte)0xbf ])) input = input[3..];
        Span<byte> record = stackalloc byte[260];
        int line = 0, used = 0;
        long basis = 0;
        bool eof = false;
        uint? entry = null;
        InvalidDataException Invalid() => new(L.Format($"Intel HEX 第 {line} 行格式、地址或记录类型无效。"));
        while (!input.IsEmpty)
        {
            if ((line++ & 1023) == 0) token.ThrowIfCancellationRequested();
            int index = input.IndexOfAny((byte)'\r', (byte)'\n');
            var row = index < 0 ? input : input[..index];
            int next = index < 0 ? input.Length : index + 1;
            if (next < input.Length && input[index] == '\r' && input[next] == '\n') next++;
            input = input[next..];
            if (row.IsEmpty) continue;
            if (eof || row[0] != ':' || row.Length is < 11 or > 521 ||
                Convert.FromHexString(row[1..], record, out _, out int bytes) != OperationStatus.Done ||
                record[0] + 5 != bytes) throw Invalid();
            int sum = 0;
            foreach (var b in record[..bytes]) sum += b;
            if ((sum & 255) != 0)
                throw new InvalidDataException(L.Format($"Intel HEX 第 {line} 行校验和错误。"));
            ushort address = BinaryPrimitives.ReadUInt16BigEndian(record[1..]);
            int count = record[0];
            byte type = record[3];
            if (type != 0 && address != 0) throw Invalid();
            var payload = record.Slice(4, count);
            switch (type)
            {
                case 0:
                    if (count == 0) break;
                    long start = basis + address + offset;
                    if (start + count > 1L << 32) throw Invalid();
                    if (blocks.Count > 0 && blocks[^1].End == start)
                        blocks[^1] = blocks[^1] with { Length = blocks[^1].Length + count };
                    else
                    {
                        if (blocks.Count >= 262144)
                            throw new InvalidDataException(L.Text("Intel HEX 的离散数据段过多，最多支持 262144 段。"));
                        blocks.Add(new(start, used, count));
                    }
                    // Decoded bytes are always shorter than the input already consumed.
                    payload.CopyTo(buffer.AsSpan(used));
                    used += count;
                    break;
                case 1 when count == 0:
                    eof = true;
                    break;
                case 2 or 4 when count == 2:
                    basis = (long)BinaryPrimitives.ReadUInt16BigEndian(payload) << (type == 2 ? 4 : 16);
                    break;
                case 3 or 5 when count == 4 && entry == null:
                    long entryAddress = type == 3
                        ? BinaryPrimitives.ReadUInt16BigEndian(payload) * 16L + BinaryPrimitives.ReadUInt16BigEndian(payload[2..])
                        : BinaryPrimitives.ReadUInt32BigEndian(payload);
                    if (entryAddress + offset > uint.MaxValue) throw Invalid();
                    entry = (uint)(entryAddress + offset);
                    break;
                default: throw Invalid();
            }
        }
        if (!eof) throw new InvalidDataException(L.Text("Intel HEX 缺少文件结束记录。"));
        blocks.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 1; i < blocks.Count; i++)
            if (blocks[i].Start < blocks[i - 1].End)
                throw new InvalidDataException(L.Format($"Intel HEX 地址 0x{blocks[i].Start:X8} 重叠。"));
        return new(buffer, used, blocks, FirmwareFormat.IntelHex, entry);
    }
}
