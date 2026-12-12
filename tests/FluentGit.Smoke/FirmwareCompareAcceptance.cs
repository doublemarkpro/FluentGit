using FluentGit.Core;

internal static partial class Program
{
    private static async Task FirmwareCompareAsync(string scratch)
    {
        string folder = Directory.CreateDirectory(Path.Combine(scratch, "firmware comparison")).FullName;
        string left = Path.Combine(folder, "before.HEX"), right = Path.Combine(folder, "after.bin");
        static string Line(ushort address, byte type, params byte[] data)
        {
            byte[] row = [(byte)data.Length, (byte)(address >> 8), (byte)address, type, .. data];
            return ":" + Convert.ToHexString(row) + unchecked((byte)-row.Sum(b => (int)b)).ToString("X2");
        }

        const string end = ":00000001FF";
        string high = Line(0, 4, 0x08, 0);
        File.WriteAllText(left, "\uFEFF" + string.Join("\r\n", high,
            Line(0x22, 0, 0xFF, 3), Line(0x20, 0, 1, 2), Line(0, 5, 8, 0, 0, 0x20), end));
        File.WriteAllBytes(right, [1, 2, 255, 3]);
        const uint origin = 0x08000020;
        var result = await FirmwareComparison.ReadAsync(new(left), new(right, Offset: origin));
        Check(result.RangeCount == 0 && result.Left.Format == FirmwareFormat.IntelHex && result.Left.Length == 4 &&
            result.Left.FirstAddress == origin && result.Left.EntryPoint == origin && result.Left.ByteAt(origin + 2) == 255,
            "Intel HEX linear address and unordered records match BIN at selected base");
        var raw = await FirmwareComparison.ReadAsync(new(left, FirmwareFormat.Binary), new(right));
        Check(raw.ChangedBytes > 0 && raw.Left.Length == new FileInfo(left).Length, "override Intel HEX to raw byte mode");
        File.WriteAllLines(left, [Line(0, 2, 0x10, 0x00), Line(0x20, 0, 1, 2), Line(0x22, 0, 0xFF, 3),
            Line(0, 3, 0x10, 0, 0, 0x20), end]);
        var segmented = await FirmwareComparison.ReadAsync(new(left, Offset: 0x10), new(right, Offset: 0x10030));
        Check(segmented.ChangedBytes == 0 && segmented.Left.EntryPoint == 0x10030, "Intel HEX segment and start records with relocation");

        File.WriteAllLines(left, [Line(0, 0, 0), Line(0, 4, 0xFF, 0xFF), Line(0xFFFF, 0, 0xFF), end]);
        File.WriteAllBytes(right, []);
        var sparse = await FirmwareComparison.ReadAsync(new(left), new(right));
        Check(sparse.RangeCount == 2 && sparse.ChangedBytes == 2 && sparse.RangeAt(1).Last == uint.MaxValue &&
            sparse.Left.ByteAt(1) == null && sparse.Left.ByteAt(uint.MaxValue) == 0xFF && sparse.FindRange(0x80000000) == 1,
            "sparse 4 GiB address span keeps holes distinct from zero and FF");
        await ExpectAsync<InvalidDataException>(() => FirmwareComparison.ReadAsync(new(left, Offset: 1), new(right)));
        var invalid = new[]
        {
            "", ":00000001FE", ":0200010000FF", ":01xx", Line(0, 0, 1), end + "\n" + end,
            Line(0, 0, 1, 2) + "\n" + Line(1, 0, 3) + "\n" + end,
            Line(0, 6, 0x12, 0x34) + "\n" + end, Line(1, 4, 1, 0) + "\n" + end,
            Line(0, 4, 255, 255) + "\n" + Line(65535, 0, 1, 2) + "\n" + end
        };
        foreach (var text in invalid)
        {
            File.WriteAllText(left, text);
            await ExpectAsync<InvalidDataException>(() => FirmwareComparison.ReadAsync(new(left), new(right)));
        }
        Check(FirmwareInput.ParseAddress("0x08000020") == origin, "malformed, overlapping, overflowing, bad checksum and missing EOF images rejected");
        await ExpectAsync<InvalidDataException>(() => Task.Run(() => FirmwareInput.ParseAddress("0x100000000")));
        await ExpectAsync<InvalidDataException>(() => Task.Run(() => FirmwareInput.ParseAddress("-1")));
        var binary = new FirmwareInput(left, FirmwareFormat.Binary, 0x2000);
        File.WriteAllBytes(left, [1, 2, 3, 4, 5, 6]);
        File.WriteAllBytes(right, [5, 4, 5, 6, 9]);
        var shifted = await FirmwareComparison.ReadAsync(binary, new(right, Offset: 0x2002));
        Check(shifted.ChangedBytes == 4 && shifted.RangeAt(0) == new FirmwareRange(0x2000, 3) &&
            shifted.RangeAt(1) == new FirmwareRange(0x2006, 1) && shifted.FindRange(0x2007) == 2,
            "unequal BIN offsets coalesce missing and modified bytes, retain trailing difference");
        await ExpectAsync<InvalidDataException>(() => FirmwareComparison.ReadAsync(binary with { Offset = uint.MaxValue }, new(right)));
        const int length = 1024 * 1024;
        var alternating = new byte[length];
        for (int i = 0; i < length; i += 2) alternating[i] = 1;
        File.WriteAllBytes(left, alternating);
        File.WriteAllBytes(right, new byte[length]);
        var many = await FirmwareComparison.ReadAsync(binary, new(right, Offset: 0x2000));
        Check(many.RangeCount == length / 2 && many.RangeAt(256).Start == 0x2200 &&
            many.RangeAt(many.RangeCount - 1).Last == 0x2000 + length - 2 && many.FindRange(0x21FF) == 256,
            "random access across half a million difference intervals");
        var random = new Random(27);
        byte?[] BuildSparse(string path)
        {
            byte?[] bytes = new byte?[4096];
            var lines = new List<string>();
            for (int i = 0; i < bytes.Length;)
            {
                int count = Math.Min(random.Next(1, 25), bytes.Length - i);
                byte[] values = new byte[count];
                for (int j = 0; j < values.Length; j++) bytes[i + j] = values[j] = (byte)random.Next(4);
                lines.Add(Line((ushort)i, 0, values));
                i += count + random.Next(5);
            }
            random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(lines));
            File.WriteAllLines(path, lines.Append(end));
            return bytes;
        }
        var a = BuildSparse(left);
        var b = BuildSparse(right);
        var mixed = await FirmwareComparison.ReadAsync(new(left), new(right, FirmwareFormat.IntelHex));
        var differences = Enumerable.Range(0, a.Length).Where(i => a[i] != b[i]);
        var addresses = Enumerable.Range(0, mixed.RangeCount).Select(mixed.RangeAt)
            .SelectMany(r => Enumerable.Range((int)r.Start, r.Length));
        Check(differences.SequenceEqual(addresses), "unordered sparse HEX ranges agree with independent per-byte comparison");
        using (var stream = File.OpenWrite(left)) stream.SetLength(BinaryDifference.MaxBytes + 1);
        await ExpectAsync<InvalidDataException>(() => FirmwareComparison.ReadAsync(binary, new(right)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await ExpectAsync<OperationCanceledException>(() => FirmwareComparison.ReadAsync(binary, new(right), cts.Token));
        Console.WriteLine("PASS firmware input limits, offset validation and cancellation");
    }
}
