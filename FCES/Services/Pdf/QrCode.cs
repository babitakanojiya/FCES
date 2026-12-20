using System.Text;

namespace FCES.Services.Pdf
{
    /// <summary>
    /// Small QR Code encoder (byte mode, error correction level M, versions 1-10 = up to 213 bytes).
    /// Based on the public QR Code specification (ISO/IEC 18004) and the reference
    /// algorithm by Project Nayuki (MIT licence). Used for the verification code on certificates.
    /// </summary>
    public sealed class QrCode
    {
        // Error correction level M
        private const int FormatBitsM = 0;
        private static readonly int[] EccCodewordsPerBlock = { -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
        private static readonly int[] NumErrorCorrectionBlocks = { -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };
        private const int MaxVersion = 10;

        public int Version { get; }
        public int Size { get; }
        private readonly bool[,] _modules;     // [y, x]
        private readonly bool[,] _isFunction;

        public bool this[int x, int y] => x >= 0 && x < Size && y >= 0 && y < Size && _modules[y, x];

        private QrCode(int version)
        {
            Version = version;
            Size = version * 4 + 17;
            _modules = new bool[Size, Size];
            _isFunction = new bool[Size, Size];
        }

        /// <summary>Encodes UTF-8 text. Throws if the text is too long for version 10.</summary>
        public static QrCode Encode(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text ?? "");

            int version = 1, dataCapacityBits = 0;
            for (; version <= MaxVersion; version++)
            {
                dataCapacityBits = GetNumDataCodewords(version) * 8;
                int countBits = version <= 9 ? 8 : 16;
                if (4 + countBits + data.Length * 8 <= dataCapacityBits) break;
            }
            if (version > MaxVersion)
                throw new ArgumentException("Text is too long for the QR code.");

            // ---- build the bit stream: mode (byte = 0100), length, data, terminator, padding
            var bits = new List<bool>();
            AppendBits(bits, 0x4, 4);
            AppendBits(bits, data.Length, version <= 9 ? 8 : 16);
            foreach (byte b in data) AppendBits(bits, b, 8);
            AppendBits(bits, 0, Math.Min(4, dataCapacityBits - bits.Count));
            AppendBits(bits, 0, (8 - bits.Count % 8) % 8);
            for (int pad = 0xEC; bits.Count < dataCapacityBits; pad ^= 0xEC ^ 0x11)
                AppendBits(bits, pad, 8);

            var dataCodewords = new byte[bits.Count / 8];
            for (int i = 0; i < bits.Count; i++)
                if (bits[i]) dataCodewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));

            var qr = new QrCode(version);
            qr.DrawFunctionPatterns();
            byte[] allCodewords = qr.AddEccAndInterleave(dataCodewords);
            qr.DrawCodewords(allCodewords);

            // choose the mask with the lowest penalty
            int bestMask = 0, minPenalty = int.MaxValue;
            for (int mask = 0; mask < 8; mask++)
            {
                qr.ApplyMask(mask);
                qr.DrawFormatBits(mask);
                int penalty = qr.GetPenaltyScore();
                if (penalty < minPenalty) { minPenalty = penalty; bestMask = mask; }
                qr.ApplyMask(mask); // undo (XOR)
            }
            qr.ApplyMask(bestMask);
            qr.DrawFormatBits(bestMask);
            return qr;
        }

        // ------------------------------------------------------------ function patterns

        private void DrawFunctionPatterns()
        {
            for (int i = 0; i < Size; i++)
            {
                SetFunctionModule(6, i, i % 2 == 0);
                SetFunctionModule(i, 6, i % 2 == 0);
            }

            DrawFinderPattern(3, 3);
            DrawFinderPattern(Size - 4, 3);
            DrawFinderPattern(3, Size - 4);

            int[] align = GetAlignmentPatternPositions();
            int n = align.Length;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                    if (!((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0)))
                        DrawAlignmentPattern(align[i], align[j]);

            DrawFormatBits(0);
            DrawVersion();
        }

        private void DrawFormatBits(int mask)
        {
            int data = FormatBitsM << 3 | mask;
            int rem = data;
            for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            int bits = (data << 10 | rem) ^ 0x5412;

            for (int i = 0; i <= 5; i++) SetFunctionModule(8, i, GetBit(bits, i));
            SetFunctionModule(8, 7, GetBit(bits, 6));
            SetFunctionModule(8, 8, GetBit(bits, 7));
            SetFunctionModule(7, 8, GetBit(bits, 8));
            for (int i = 9; i < 15; i++) SetFunctionModule(14 - i, 8, GetBit(bits, i));

            for (int i = 0; i < 8; i++) SetFunctionModule(Size - 1 - i, 8, GetBit(bits, i));
            for (int i = 8; i < 15; i++) SetFunctionModule(8, Size - 15 + i, GetBit(bits, i));
            SetFunctionModule(8, Size - 8, true); // dark module
        }

        private void DrawVersion()
        {
            if (Version < 7) return;
            int rem = Version;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            int bits = Version << 12 | rem;
            for (int i = 0; i < 18; i++)
            {
                bool bit = GetBit(bits, i);
                int a = Size - 11 + i % 3, b = i / 3;
                SetFunctionModule(a, b, bit);
                SetFunctionModule(b, a, bit);
            }
        }

        private void DrawFinderPattern(int x, int y)
        {
            for (int dy = -4; dy <= 4; dy++)
                for (int dx = -4; dx <= 4; dx++)
                {
                    int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    int xx = x + dx, yy = y + dy;
                    if (xx >= 0 && xx < Size && yy >= 0 && yy < Size)
                        SetFunctionModule(xx, yy, dist != 2 && dist != 4);
                }
        }

        private void DrawAlignmentPattern(int x, int y)
        {
            for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                    SetFunctionModule(x + dx, y + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
        }

        private void SetFunctionModule(int x, int y, bool dark)
        {
            _modules[y, x] = dark;
            _isFunction[y, x] = true;
        }

        private int[] GetAlignmentPatternPositions()
        {
            if (Version == 1) return Array.Empty<int>();
            int numAlign = Version / 7 + 2;
            int step = (Version * 4 + numAlign * 2 + 1) / (numAlign * 2 - 2) * 2;
            var result = new int[numAlign];
            result[0] = 6;
            for (int i = numAlign - 1, pos = Size - 7; i >= 1; i--, pos -= step) result[i] = pos;
            return result;
        }

        // ------------------------------------------------------------ data + error correction

        private byte[] AddEccAndInterleave(byte[] data)
        {
            int numBlocks = NumErrorCorrectionBlocks[Version];
            int blockEccLen = EccCodewordsPerBlock[Version];
            int rawCodewords = GetNumRawDataModules(Version) / 8;
            int numShortBlocks = numBlocks - rawCodewords % numBlocks;
            int shortBlockLen = rawCodewords / numBlocks;

            var blocks = new List<byte[]>();
            byte[] divisor = ReedSolomonComputeDivisor(blockEccLen);
            for (int i = 0, k = 0; i < numBlocks; i++)
            {
                int datLen = shortBlockLen - blockEccLen + (i < numShortBlocks ? 0 : 1);
                byte[] dat = data.Skip(k).Take(datLen).ToArray();
                k += datLen;
                byte[] ecc = ReedSolomonComputeRemainder(dat, divisor);
                var block = new byte[shortBlockLen + 1];
                Array.Copy(dat, 0, block, 0, dat.Length);
                // short blocks get a dummy byte at position (shortBlockLen - blockEccLen) that is skipped below
                int eccStart = shortBlockLen + 1 - blockEccLen;
                Array.Copy(ecc, 0, block, eccStart, ecc.Length);
                blocks.Add(block);
            }

            var result = new byte[rawCodewords];
            int idx = 0;
            for (int i = 0; i < blocks[0].Length; i++)
                for (int j = 0; j < blocks.Count; j++)
                    if (i != shortBlockLen - blockEccLen || j >= numShortBlocks)
                        result[idx++] = blocks[j][i];
            return result;
        }

        private void DrawCodewords(byte[] data)
        {
            int i = 0;
            for (int right = Size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                for (int vert = 0; vert < Size; vert++)
                    for (int j = 0; j < 2; j++)
                    {
                        int x = right - j;
                        bool upward = ((right + 1) & 2) == 0;
                        int y = upward ? Size - 1 - vert : vert;
                        if (!_isFunction[y, x] && i < data.Length * 8)
                        {
                            _modules[y, x] = GetBit(data[i >> 3], 7 - (i & 7));
                            i++;
                        }
                    }
            }
        }

        private void ApplyMask(int mask)
        {
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    bool invert = mask switch
                    {
                        0 => (x + y) % 2 == 0,
                        1 => y % 2 == 0,
                        2 => x % 3 == 0,
                        3 => (x + y) % 3 == 0,
                        4 => (x / 3 + y / 2) % 2 == 0,
                        5 => x * y % 2 + x * y % 3 == 0,
                        6 => (x * y % 2 + x * y % 3) % 2 == 0,
                        _ => ((x + y) % 2 + x * y % 3) % 2 == 0
                    };
                    if (invert && !_isFunction[y, x]) _modules[y, x] = !_modules[y, x];
                }
        }

        /// <summary>Penalty rules 1, 2 and 4 of the specification (rule 3 only fine-tunes the choice).</summary>
        private int GetPenaltyScore()
        {
            int result = 0;
            for (int y = 0; y < Size; y++)
            {
                int run = 1;
                for (int x = 1; x < Size; x++)
                {
                    if (_modules[y, x] == _modules[y, x - 1]) { run++; if (run == 5) result += 3; else if (run > 5) result++; }
                    else run = 1;
                }
            }
            for (int x = 0; x < Size; x++)
            {
                int run = 1;
                for (int y = 1; y < Size; y++)
                {
                    if (_modules[y, x] == _modules[y - 1, x]) { run++; if (run == 5) result += 3; else if (run > 5) result++; }
                    else run = 1;
                }
            }
            for (int y = 0; y < Size - 1; y++)
                for (int x = 0; x < Size - 1; x++)
                {
                    bool c = _modules[y, x];
                    if (c == _modules[y, x + 1] && c == _modules[y + 1, x] && c == _modules[y + 1, x + 1]) result += 3;
                }
            int dark = 0;
            foreach (bool m in _modules) if (m) dark++;
            int total = Size * Size;
            int k = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
            result += Math.Max(0, k) * 10;
            return result;
        }

        // ------------------------------------------------------------ math helpers

        private static int GetNumRawDataModules(int ver)
        {
            int result = (16 * ver + 128) * ver + 64;
            if (ver >= 2)
            {
                int numAlign = ver / 7 + 2;
                result -= (25 * numAlign - 10) * numAlign - 55;
                if (ver >= 7) result -= 36;
            }
            return result;
        }

        private static int GetNumDataCodewords(int ver) =>
            GetNumRawDataModules(ver) / 8 - EccCodewordsPerBlock[ver] * NumErrorCorrectionBlocks[ver];

        private static byte[] ReedSolomonComputeDivisor(int degree)
        {
            var result = new byte[degree];
            result[degree - 1] = 1;
            int root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < result.Length; j++)
                {
                    result[j] = (byte)Multiply(result[j], root);
                    if (j + 1 < result.Length) result[j] ^= result[j + 1];
                }
                root = Multiply(root, 0x02);
            }
            return result;
        }

        private static byte[] ReedSolomonComputeRemainder(byte[] data, byte[] divisor)
        {
            var result = new byte[divisor.Length];
            foreach (byte b in data)
            {
                int factor = b ^ result[0];
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[^1] = 0;
                for (int i = 0; i < result.Length; i++) result[i] ^= (byte)Multiply(divisor[i], factor);
            }
            return result;
        }

        private static int Multiply(int x, int y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                z ^= ((y >> i) & 1) * x;
            }
            return z & 0xFF;
        }

        private static void AppendBits(List<bool> bits, int value, int length)
        {
            for (int i = length - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0);
        }

        private static bool GetBit(int x, int i) => ((x >> i) & 1) != 0;
    }
}
