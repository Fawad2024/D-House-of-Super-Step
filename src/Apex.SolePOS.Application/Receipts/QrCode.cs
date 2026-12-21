using System.Text;

namespace Apex.SolePOS.Application.Receipts;

/// <summary>
/// A QR code (ISO/IEC 18004) of a short text, for the document number under a receipt: byte mode, error correction
/// level M (about 15 % of the code may be damaged), versions 1 to 10 (up to 213 bytes). Small and self-contained so
/// the app needs no extra library.
/// </summary>
public sealed class QrCode
{
    public const int MaxVersion = 10;

    // Per version (index 1..10) at level M: error correction codewords per block, and the blocks as (count, data codewords).
    private static readonly (int Ec, (int Count, int Data)[] Blocks)[] LevelM =
    [
        default,
        (10, [(1, 16)]),
        (16, [(1, 28)]),
        (26, [(1, 44)]),
        (18, [(2, 32)]),
        (24, [(2, 43)]),
        (16, [(4, 27)]),
        (18, [(4, 31)]),
        (22, [(2, 38), (2, 39)]),
        (22, [(3, 36), (2, 37)]),
        (26, [(4, 43), (1, 44)]),
    ];

    private static readonly int[][] AlignmentCentres =
    [
        [], [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50],
    ];

    private readonly bool[,] _modules;
    private readonly bool[,] _function;

    private QrCode(int version)
    {
        Version = version;
        Size = (version * 4) + 17;
        _modules = new bool[Size, Size];
        _function = new bool[Size, Size];
    }

    public int Version { get; }

    /// <summary>Modules per side (without the quiet zone, which the printer leaves blank: 4 modules).</summary>
    public int Size { get; }

    public int Mask { get; private set; }

    /// <summary>True when the module at the row and column is dark.</summary>
    public bool this[int row, int column] => _modules[row, column];

    /// <summary>Encodes the text as UTF-8. <paramref name="mask"/> fixes the mask (0–7); by default the best one is chosen.</summary>
    public static QrCode Encode(string text, int? mask = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (mask is < 0 or > 7)
        {
            throw new ArgumentOutOfRangeException(nameof(mask));
        }

        var data = Encoding.UTF8.GetBytes(text);
        var version = 1;
        while (version <= MaxVersion && DataCapacity(version) * 8 < 4 + CountBits(version) + (data.Length * 8))
        {
            version++;
        }

        if (version > MaxVersion)
        {
            throw new ArgumentException("The text is too long for a receipt QR code.", nameof(text));
        }

        var code = new QrCode(version);
        code.DrawFunctionPatterns();
        code.DrawCodewords(AddErrorCorrection(version, DataCodewords(version, data)));
        if (mask is { } fixedMask)
        {
            code.ApplyMask(fixedMask);
            code.DrawFormat(fixedMask);
            code.Mask = fixedMask;
            return code;
        }

        var best = 0;
        var lowest = int.MaxValue;
        for (var candidate = 0; candidate < 8; candidate++)
        {
            code.ApplyMask(candidate);
            code.DrawFormat(candidate);
            var penalty = code.Penalty();
            if (penalty < lowest)
            {
                best = candidate;
                lowest = penalty;
            }

            code.ApplyMask(candidate);
        }

        code.ApplyMask(best);
        code.DrawFormat(best);
        code.Mask = best;
        return code;
    }

    private static int CountBits(int version) => version <= 9 ? 8 : 16;

    private static int DataCapacity(int version) => LevelM[version].Blocks.Sum(b => b.Count * b.Data);

    private static byte[] DataCodewords(int version, byte[] data)
    {
        var bits = new List<bool>();
        void Append(int value, int length)
        {
            for (var i = length - 1; i >= 0; i--)
            {
                bits.Add(((value >> i) & 1) != 0);
            }
        }

        Append(0b0100, 4);
        Append(data.Length, CountBits(version));
        foreach (var value in data)
        {
            Append(value, 8);
        }

        var capacity = DataCapacity(version) * 8;
        Append(0, Math.Min(4, capacity - bits.Count));
        Append(0, (8 - (bits.Count % 8)) % 8);
        for (var pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11)
        {
            Append(pad, 8);
        }

        var result = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                result[i >> 3] |= (byte)(0x80 >> (i & 7));
            }
        }

        return result;
    }

    private static byte[] AddErrorCorrection(int version, byte[] data)
    {
        var (ecLength, groups) = LevelM[version];
        var divisor = ReedSolomonDivisor(ecLength);
        var blocks = new List<(byte[] Data, byte[] Ec)>();
        var offset = 0;
        foreach (var (count, length) in groups)
        {
            for (var b = 0; b < count; b++)
            {
                var block = data[offset..(offset + length)];
                offset += length;
                blocks.Add((block, ReedSolomonRemainder(block, divisor)));
            }
        }

        var result = new List<byte>();
        var longest = blocks.Max(b => b.Data.Length);
        for (var i = 0; i < longest; i++)
        {
            result.AddRange(blocks.Where(b => i < b.Data.Length).Select(b => b.Data[i]));
        }

        for (var i = 0; i < ecLength; i++)
        {
            result.AddRange(blocks.Select(b => b.Ec[i]));
        }

        return [.. result];
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Multiply(result[j], root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }

            root = Multiply(root, 0x02);
        }

        return result;
    }

    private static byte[] ReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var value in data)
        {
            var factor = value ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++)
            {
                result[i] ^= Multiply(divisor[i], factor);
            }
        }

        return result;
    }

    private static byte Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return (byte)z;
    }

    private void Set(int column, int row, bool dark)
    {
        _modules[row, column] = dark;
        _function[row, column] = true;
    }

    private void DrawFunctionPatterns()
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }

        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);
        var centres = AlignmentCentres[Version];
        for (var i = 0; i < centres.Length; i++)
        {
            for (var j = 0; j < centres.Length; j++)
            {
                var corner = (i == 0 && j == 0) || (i == 0 && j == centres.Length - 1) || (i == centres.Length - 1 && j == 0);
                if (!corner)
                {
                    for (var dy = -2; dy <= 2; dy++)
                    {
                        for (var dx = -2; dx <= 2; dx++)
                        {
                            Set(centres[i] + dx, centres[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                        }
                    }
                }
            }
        }

        DrawFormat(0);
        if (Version >= 7)
        {
            var remainder = Version;
            for (var i = 0; i < 12; i++)
            {
                remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
            }

            var bits = (Version << 12) | remainder;
            for (var i = 0; i < 18; i++)
            {
                var dark = ((bits >> i) & 1) != 0;
                var a = Size - 11 + (i % 3);
                var b = i / 3;
                Set(a, b, dark);
                Set(b, a, dark);
            }
        }
    }

    private void DrawFinder(int x, int y)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                var column = x + dx;
                var row = y + dy;
                if (column >= 0 && column < Size && row >= 0 && row < Size)
                {
                    Set(column, row, distance != 2 && distance != 4);
                }
            }
        }
    }

    private void DrawFormat(int mask)
    {
        // Level M is 00 in the format bits.
        var data = mask;
        var remainder = data;
        for (var i = 0; i < 10; i++)
        {
            remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        }

        var bits = ((data << 10) | remainder) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) != 0;
        for (var i = 0; i <= 5; i++)
        {
            Set(8, i, Bit(i));
        }

        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (var i = 9; i < 15; i++)
        {
            Set(14 - i, 8, Bit(i));
        }

        for (var i = 0; i < 8; i++)
        {
            Set(Size - 1 - i, 8, Bit(i));
        }

        for (var i = 8; i < 15; i++)
        {
            Set(8, Size - 15 + i, Bit(i));
        }

        Set(8, Size - 8, true);
    }

    private void DrawCodewords(byte[] data)
    {
        var index = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            for (var vertical = 0; vertical < Size; vertical++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - vertical : vertical;
                    if (!_function[y, x] && index < data.Length * 8)
                    {
                        _modules[y, x] = ((data[index >> 3] >> (7 - (index & 7))) & 1) != 0;
                        index++;
                    }
                }
            }
        }
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => ((x / 3) + (y / 2)) % 2 == 0,
                    5 => ((x * y % 2) + (x * y % 3)) == 0,
                    6 => ((x * y % 2) + (x * y % 3)) % 2 == 0,
                    _ => (((x + y) % 2) + (x * y % 3)) % 2 == 0,
                };
                if (invert && !_function[y, x])
                {
                    _modules[y, x] = !_modules[y, x];
                }
            }
        }
    }

    /// <summary>The standard penalty of the four rules; the mask with the lowest is used.</summary>
    private int Penalty()
    {
        var penalty = 0;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var a = 0; a < Size; a++)
            {
                var run = 0;
                var previous = false;
                var line = new bool[Size];
                for (var b = 0; b < Size; b++)
                {
                    var dark = pass == 0 ? _modules[a, b] : _modules[b, a];
                    line[b] = dark;
                    if (b > 0 && dark == previous)
                    {
                        run++;
                    }
                    else
                    {
                        if (run >= 5)
                        {
                            penalty += run - 2;
                        }

                        run = 1;
                    }

                    previous = dark;
                }

                if (run >= 5)
                {
                    penalty += run - 2;
                }

                for (var b = 0; b + 10 < Size + 1; b++)
                {
                    if (Finderlike(line, b))
                    {
                        penalty += 40;
                    }
                }
            }
        }

        for (var y = 0; y + 1 < Size; y++)
        {
            for (var x = 0; x + 1 < Size; x++)
            {
                var dark = _modules[y, x];
                if (dark == _modules[y, x + 1] && dark == _modules[y + 1, x] && dark == _modules[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        var darkCount = 0;
        foreach (var module in _modules)
        {
            darkCount += module ? 1 : 0;
        }

        var total = Size * Size;
        var k = ((Math.Abs((darkCount * 20) - (total * 10)) + total - 1) / total) - 1;
        return penalty + (Math.Max(k, 0) * 10);
    }

    private static bool Finderlike(bool[] line, int start)
    {
        // 1:1:3:1:1 dark-light-dark-light-dark with four light modules on one side.
        bool[] pattern = [true, false, true, true, true, false, true];
        if (start + 7 > line.Length)
        {
            return false;
        }

        for (var i = 0; i < 7; i++)
        {
            if (line[start + i] != pattern[i])
            {
                return false;
            }
        }

        bool Light(int from) => from >= 0 && from + 4 <= line.Length && !line[from] && !line[from + 1] && !line[from + 2] && !line[from + 3];
        return Light(start - 4) || Light(start + 7);
    }
}
