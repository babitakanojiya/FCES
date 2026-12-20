using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace FCES.Services.Pdf
{
    /// <summary>Standard PDF fonts (built into every PDF viewer, nothing to embed).</summary>
    public enum PdfFont
    {
        Helvetica,
        HelveticaBold,
        TimesRoman,
        TimesBold,
        TimesItalic,
        TimesBoldItalic
    }

    public enum PdfAlign
    {
        Left,
        Center,
        Right
    }

    /// <summary>
    /// Minimal single-page PDF writer with no external packages.
    /// Supports rectangles, lines, filled/stroked shapes, text in the 14 standard fonts
    /// (Latin characters) and baseline JPEG images. Coordinates are in points, origin bottom-left.
    /// </summary>
    public sealed class SimplePdfDocument
    {
        private static readonly string[] FontNames =
            { "Helvetica", "Helvetica-Bold", "Times-Roman", "Times-Bold", "Times-Italic", "Times-BoldItalic" };

        private readonly StringBuilder _content = new();
        private readonly List<(string Name, byte[] Data, int Width, int Height, int Components, bool MaskLight)> _images = new();

        public double Width { get; }
        public double Height { get; }

        public SimplePdfDocument(double width, double height)
        {
            Width = width;
            Height = height;
        }

        /// <summary>A4 landscape (842 x 595 pt).</summary>
        public static SimplePdfDocument A4Landscape() => new(842, 595);

        // ------------------------------------------------------------ drawing

        public void SetFillColor(string hex) { var (r, g, b) = Rgb(hex); Op($"{N(r)} {N(g)} {N(b)} rg"); }
        public void SetStrokeColor(string hex) { var (r, g, b) = Rgb(hex); Op($"{N(r)} {N(g)} {N(b)} RG"); }
        public void SetLineWidth(double w) => Op($"{N(w)} w");

        public void FillRect(double x, double y, double w, double h, string hex)
        {
            SetFillColor(hex);
            Op($"{N(x)} {N(y)} {N(w)} {N(h)} re f");
        }

        public void StrokeRect(double x, double y, double w, double h, string hex, double lineWidth)
        {
            SetStrokeColor(hex);
            SetLineWidth(lineWidth);
            Op($"{N(x)} {N(y)} {N(w)} {N(h)} re S");
        }

        public void Line(double x1, double y1, double x2, double y2, string hex, double lineWidth)
        {
            SetStrokeColor(hex);
            SetLineWidth(lineWidth);
            Op($"{N(x1)} {N(y1)} m {N(x2)} {N(y2)} l S");
        }

        /// <summary>Filled polygon (e.g. decorative corners and ribbons).</summary>
        public void FillPolygon(string hex, params (double X, double Y)[] points)
        {
            if (points.Length < 3) return;
            SetFillColor(hex);
            var sb = new StringBuilder();
            sb.Append($"{N(points[0].X)} {N(points[0].Y)} m");
            for (int i = 1; i < points.Length; i++) sb.Append($" {N(points[i].X)} {N(points[i].Y)} l");
            sb.Append(" h f");
            Op(sb.ToString());
        }

        /// <summary>Filled circle approximated with four Bezier curves.</summary>
        public void FillCircle(double cx, double cy, double r, string hex)
        {
            const double k = 0.5523;
            SetFillColor(hex);
            Op($"{N(cx + r)} {N(cy)} m " +
               $"{N(cx + r)} {N(cy + k * r)} {N(cx + k * r)} {N(cy + r)} {N(cx)} {N(cy + r)} c " +
               $"{N(cx - k * r)} {N(cy + r)} {N(cx - r)} {N(cy + k * r)} {N(cx - r)} {N(cy)} c " +
               $"{N(cx - r)} {N(cy - k * r)} {N(cx - k * r)} {N(cy - r)} {N(cx)} {N(cy - r)} c " +
               $"{N(cx + k * r)} {N(cy - r)} {N(cx + r)} {N(cy - k * r)} {N(cx + r)} {N(cy)} c f");
        }

        /// <summary>Draws one line of text. y is the baseline.</summary>
        public void Text(double x, double y, string text, PdfFont font, double size, string hex = "#000000",
                         PdfAlign align = PdfAlign.Left, double letterSpacing = 0)
        {
            if (string.IsNullOrEmpty(text)) return;
            string safe = ToWinAnsi(text);
            double w = MeasureText(safe, font, size) + letterSpacing * Math.Max(0, safe.Length - 1);
            double startX = align switch
            {
                PdfAlign.Center => x - w / 2,
                PdfAlign.Right => x - w,
                _ => x
            };
            var (r, g, b) = Rgb(hex);
            string spacing = letterSpacing != 0 ? $"{N(letterSpacing)} Tc " : "";
            Op($"BT {N(r)} {N(g)} {N(b)} rg /F{(int)font + 1} {N(size)} Tf {spacing}{N(startX)} {N(y)} Td ({Escape(safe)}) Tj {(letterSpacing != 0 ? "0 Tc " : "")}ET");
        }

        /// <summary>Draws text wrapped to a width; returns the baseline y below the last line.</summary>
        public double TextWrapped(double x, double y, double maxWidth, string text, PdfFont font, double size,
                                  string hex = "#000000", PdfAlign align = PdfAlign.Left, double lineHeight = 0, int maxLines = 0)
        {
            if (lineHeight <= 0) lineHeight = size * 1.35;
            var lines = WrapText(text, font, size, maxWidth);
            if (maxLines > 0 && lines.Count > maxLines)
            {
                lines = lines.Take(maxLines).ToList();
                lines[^1] = lines[^1].TrimEnd('.', ',', ' ') + "...";
            }
            foreach (var line in lines)
            {
                Text(x, y, line, font, size, hex, align);
                y -= lineHeight;
            }
            return y;
        }

        public List<string> WrapText(string text, PdfFont font, double size, double maxWidth)
        {
            var result = new List<string>();
            foreach (var paragraph in (text ?? "").Replace("\r", "").Split('\n'))
            {
                var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var line = new StringBuilder();
                foreach (var word in words)
                {
                    string candidate = line.Length == 0 ? word : line + " " + word;
                    if (MeasureText(ToWinAnsi(candidate), font, size) <= maxWidth || line.Length == 0)
                    {
                        line.Clear().Append(candidate);
                    }
                    else
                    {
                        result.Add(line.ToString());
                        line.Clear().Append(word);
                    }
                }
                if (line.Length > 0) result.Add(line.ToString());
            }
            return result;
        }

        /// <summary>Largest font size (down to minSize) at which the text (with optional letter spacing) fits in maxWidth.</summary>
        public double FitFontSize(string text, PdfFont font, double preferred, double minSize, double maxWidth, double letterSpacing = 0)
        {
            string safe = ToWinAnsi(text ?? "");
            double extra = letterSpacing * Math.Max(0, safe.Length - 1);
            double size = preferred;
            while (size > minSize && MeasureText(safe, font, size) + extra > maxWidth) size -= 0.5;
            return size;
        }

        /// <summary>
        /// Places a baseline (non-progressive) JPEG image.
        /// maskLightBackground makes near-white / paper-coloured pixels transparent (for signatures and stamps).
        /// </summary>
        public void Image(byte[] jpeg, double x, double y, double w, double h, bool maskLightBackground = false)
        {
            var (iw, ih, comps) = ReadJpegInfo(jpeg);
            string name = "Im" + (_images.Count + 1);
            _images.Add((name, jpeg, iw, ih, comps, maskLightBackground));
            // "Multiply" blending: white / cream image backgrounds blend into the page colour
            Op($"q /GSm gs {N(w)} 0 0 {N(h)} {N(x)} {N(y)} cm /{name} Do Q");
        }

        /// <summary>Image size in pixels, used to keep the aspect ratio.</summary>
        public static (int Width, int Height) JpegSize(byte[] jpeg)
        {
            var (w, h, _) = ReadJpegInfo(jpeg);
            return (w, h);
        }

        public static double MeasureText(string text, PdfFont font, double size)
        {
            short[] table = font switch
            {
                PdfFont.Helvetica => Helvetica,
                PdfFont.HelveticaBold => HelveticaBold,
                PdfFont.TimesRoman => TimesRoman,
                PdfFont.TimesBold => TimesBold,
                PdfFont.TimesItalic => TimesItalic,
                _ => TimesBoldItalic
            };
            double total = 0;
            foreach (char c in text)
            {
                int code = c;
                total += code >= 32 && code <= 255 ? table[code - 32] : 500;
            }
            return total * size / 1000.0;
        }

        // ------------------------------------------------------------ output

        public byte[] ToBytes()
        {
            byte[] contentBytes = Compress(Encoding.ASCII.GetBytes(_content.ToString()));
            var objects = new List<byte[]>();

            // 1 catalog, 2 pages, 3 page, 4 content, 5..10 fonts, 11.. images
            int firstFont = 5;
            int firstImage = firstFont + FontNames.Length;

            var fontRefs = string.Join(" ", FontNames.Select((_, i) => $"/F{i + 1} {firstFont + i} 0 R"));
            var imageRefs = string.Join(" ", _images.Select((im, i) => $"/{im.Name} {firstImage + i} 0 R"));

            objects.Add(Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
            objects.Add(Ascii("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"));
            objects.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(Width)} {N(Height)}] " +
                              $"/Resources << /Font << {fontRefs} >> /XObject << {imageRefs} >> /ExtGState << /GSm << /Type /ExtGState /BM /Multiply >> >> >> /Contents 4 0 R >>"));
            objects.Add(Stream($"<< /Length {contentBytes.Length} /Filter /FlateDecode >>", contentBytes));
            foreach (var f in FontNames)
                objects.Add(Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /{f} /Encoding /WinAnsiEncoding >>"));
            foreach (var im in _images)
            {
                string cs = im.Components == 1 ? "/DeviceGray" : im.Components == 4 ? "/DeviceCMYK" : "/DeviceRGB";
                string decode = im.Components == 4 ? " /Decode [1 0 1 0 1 0 1 0]" : "";
                string mask = !im.MaskLight ? "" : im.Components == 1 ? " /Mask [200 255]" : im.Components == 3 ? " /Mask [200 255 195 255 185 255]" : "";
                objects.Add(Stream($"<< /Type /XObject /Subtype /Image /Width {im.Width} /Height {im.Height} /ColorSpace {cs} " +
                                   $"/BitsPerComponent 8 /Filter /DCTDecode{decode}{mask} /Length {im.Data.Length} >>", im.Data));
            }

            using var ms = new MemoryStream();
            void Write(byte[] b) => ms.Write(b, 0, b.Length);
            Write(Ascii("%PDF-1.4\n%\u00e2\u00e3\u00cf\u00d3\n"));
            var offsets = new List<long>();
            for (int i = 0; i < objects.Count; i++)
            {
                offsets.Add(ms.Position);
                Write(Ascii($"{i + 1} 0 obj\n"));
                Write(objects[i]);
                Write(Ascii("\nendobj\n"));
            }
            long xref = ms.Position;
            var sb = new StringBuilder();
            sb.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
            foreach (var o in offsets) sb.Append(o.ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
            sb.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R /Info << /Producer (FCES) /Creator (FCES Certificate Generator) >> >>\nstartxref\n{xref}\n%%EOF\n");
            Write(Ascii(sb.ToString()));
            return ms.ToArray();
        }

        // ------------------------------------------------------------ helpers

        private void Op(string s) => _content.Append(s).Append('\n');

        private static string N(double v) => Math.Round(v, 3).ToString("0.###", CultureInfo.InvariantCulture);

        private static byte[] Ascii(string s) => Encoding.Latin1.GetBytes(s);

        private static byte[] Stream(string dict, byte[] data)
        {
            var head = Ascii(dict + "\nstream\n");
            var tail = Ascii("\nendstream");
            var all = new byte[head.Length + data.Length + tail.Length];
            Buffer.BlockCopy(head, 0, all, 0, head.Length);
            Buffer.BlockCopy(data, 0, all, head.Length, data.Length);
            Buffer.BlockCopy(tail, 0, all, head.Length + data.Length, tail.Length);
            return all;
        }

        private static byte[] Compress(byte[] data)
        {
            using var output = new MemoryStream();
            using (var z = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
                z.Write(data, 0, data.Length);
            return output.ToArray();
        }

        private static (double, double, double) Rgb(string hex)
        {
            hex = hex.TrimStart('#');
            int v = int.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return (((v >> 16) & 255) / 255.0, ((v >> 8) & 255) / 255.0, (v & 255) / 255.0);
        }

        /// <summary>Maps text to the Latin-1 range used by the standard fonts (common punctuation is converted, other characters become '?').</summary>
        public static string ToWinAnsi(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text)
            {
                switch (c)
                {
                    case '\u2013': case '\u2014': sb.Append('-'); break;
                    case '\u2018': case '\u2019': sb.Append('\''); break;
                    case '\u201C': case '\u201D': sb.Append('"'); break;
                    case '\u2022': sb.Append('\u00B7'); break;
                    case '\u20B9': sb.Append("Rs."); break;
                    case '\u2026': sb.Append("..."); break;
                    default: sb.Append(c >= 32 && c <= 255 ? c : (char.IsWhiteSpace(c) ? ' ' : '?')); break;
                }
            }
            return sb.ToString();
        }

        private static string Escape(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c == '(' || c == ')' || c == '\\') sb.Append('\\');
                sb.Append(c);
            }
            return sb.ToString();
        }

        private static (int Width, int Height, int Components) ReadJpegInfo(byte[] data)
        {
            if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
                throw new InvalidDataException("Image is not a JPEG file.");
            int i = 2;
            while (i + 9 < data.Length)
            {
                if (data[i] != 0xFF) { i++; continue; }
                byte marker = data[i + 1];
                if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) { i += 2; continue; }
                int len = (data[i + 2] << 8) | data[i + 3];
                // SOF0 (baseline) / SOF1 (extended). Progressive JPEGs (SOF2) are rejected for best viewer compatibility.
                if (marker == 0xC0 || marker == 0xC1)
                {
                    int h = (data[i + 5] << 8) | data[i + 6];
                    int w = (data[i + 7] << 8) | data[i + 8];
                    int comps = data[i + 9];
                    return (w, h, comps);
                }
                if (marker == 0xC2)
                    throw new InvalidDataException("Progressive JPEG images are not supported; save the image as a baseline JPEG.");
                i += 2 + len;
            }
            throw new InvalidDataException("JPEG size information not found.");
        }

        // ------------------------------------------------------------ font metrics (Adobe standard 14 fonts)

        // Helvetica: widths for characters 32-255 (Latin-1), 1/1000 em
        private static readonly short[] Helvetica = {
            278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278,
            556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 278, 278, 584, 584, 584, 556,
            1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778,
            667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556,
            333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833, 556, 556,
            556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            278, 333, 556, 556, 556, 556, 260, 556, 333, 737, 370, 556, 584, 333, 737, 333,
            400, 584, 333, 333, 333, 556, 537, 278, 333, 333, 365, 556, 834, 834, 834, 611,
            667, 667, 667, 667, 667, 667, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278,
            722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611,
            556, 556, 556, 556, 556, 556, 889, 500, 556, 556, 556, 556, 278, 278, 278, 278,
            556, 556, 556, 556, 556, 556, 556, 584, 611, 556, 556, 556, 556, 500, 556, 500
        };

        // Helvetica-Bold: widths for characters 32-255 (Latin-1), 1/1000 em
        private static readonly short[] HelveticaBold = {
            278, 333, 474, 556, 556, 889, 722, 238, 333, 333, 389, 584, 278, 333, 278, 278,
            556, 556, 556, 556, 556, 556, 556, 556, 556, 556, 333, 333, 584, 584, 584, 611,
            975, 722, 722, 722, 722, 667, 611, 778, 722, 278, 556, 722, 611, 833, 722, 778,
            667, 778, 722, 667, 611, 722, 667, 944, 667, 667, 611, 333, 278, 333, 584, 556,
            333, 556, 611, 556, 611, 556, 333, 611, 611, 278, 278, 556, 278, 889, 611, 611,
            611, 611, 389, 556, 333, 611, 556, 778, 556, 556, 500, 389, 280, 389, 584, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            278, 333, 556, 556, 556, 556, 280, 556, 333, 737, 370, 556, 584, 333, 737, 333,
            400, 584, 333, 333, 333, 611, 556, 278, 333, 333, 365, 556, 834, 834, 834, 611,
            722, 722, 722, 722, 722, 722, 1000, 722, 667, 667, 667, 667, 278, 278, 278, 278,
            722, 722, 778, 778, 778, 778, 778, 584, 778, 722, 722, 722, 722, 667, 667, 611,
            556, 556, 556, 556, 556, 556, 889, 556, 556, 556, 556, 556, 278, 278, 278, 278,
            611, 611, 611, 611, 611, 611, 611, 584, 611, 611, 611, 611, 611, 556, 611, 556
        };

        // Times-Roman: widths for characters 32-255 (Latin-1), 1/1000 em
        private static readonly short[] TimesRoman = {
            250, 333, 408, 500, 500, 833, 778, 180, 333, 333, 500, 564, 250, 333, 250, 278,
            500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 278, 278, 564, 564, 564, 444,
            921, 722, 667, 667, 722, 611, 556, 722, 722, 333, 389, 722, 611, 889, 722, 722,
            556, 722, 667, 556, 611, 722, 722, 944, 722, 722, 611, 333, 278, 333, 469, 500,
            333, 444, 500, 444, 500, 444, 333, 500, 500, 278, 278, 500, 278, 778, 500, 500,
            500, 500, 333, 389, 278, 500, 500, 722, 500, 500, 444, 480, 200, 480, 541, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            250, 333, 500, 500, 500, 500, 200, 500, 333, 760, 276, 500, 564, 333, 760, 333,
            400, 564, 300, 300, 333, 500, 453, 250, 333, 300, 310, 500, 750, 750, 750, 444,
            722, 722, 722, 722, 722, 722, 889, 667, 611, 611, 611, 611, 333, 333, 333, 333,
            722, 722, 722, 722, 722, 722, 722, 564, 722, 722, 722, 722, 722, 722, 556, 500,
            444, 444, 444, 444, 444, 444, 667, 444, 444, 444, 444, 444, 278, 278, 278, 278,
            500, 500, 500, 500, 500, 500, 500, 564, 500, 500, 500, 500, 500, 500, 500, 500
        };

        // Times-Bold: widths for characters 32-255 (Latin-1), 1/1000 em
        private static readonly short[] TimesBold = {
            250, 333, 555, 500, 500, 1000, 833, 278, 333, 333, 500, 570, 250, 333, 250, 278,
            500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 333, 333, 570, 570, 570, 500,
            930, 722, 667, 722, 722, 667, 611, 778, 778, 389, 500, 778, 667, 944, 722, 778,
            611, 778, 722, 556, 667, 722, 722, 1000, 722, 722, 667, 333, 278, 333, 581, 500,
            333, 500, 556, 444, 556, 444, 333, 500, 556, 278, 333, 556, 278, 833, 556, 500,
            556, 556, 444, 389, 333, 556, 500, 722, 500, 500, 444, 394, 220, 394, 520, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            250, 333, 500, 500, 500, 500, 220, 500, 333, 747, 300, 500, 570, 333, 747, 333,
            400, 570, 300, 300, 333, 556, 540, 250, 333, 300, 330, 500, 750, 750, 750, 500,
            722, 722, 722, 722, 722, 722, 1000, 722, 667, 667, 667, 667, 389, 389, 389, 389,
            722, 722, 778, 778, 778, 778, 778, 570, 778, 722, 722, 722, 722, 722, 611, 556,
            500, 500, 500, 500, 500, 500, 722, 444, 444, 444, 444, 444, 278, 278, 278, 278,
            500, 556, 500, 500, 500, 500, 500, 570, 500, 556, 556, 556, 556, 500, 556, 500
        };

        // Times-Italic: widths for characters 32-255 (Latin-1), 1/1000 em
        private static readonly short[] TimesItalic = {
            250, 333, 420, 500, 500, 833, 778, 214, 333, 333, 500, 675, 250, 333, 250, 278,
            500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 333, 333, 675, 675, 675, 500,
            920, 611, 611, 667, 722, 611, 611, 722, 722, 333, 444, 667, 556, 833, 667, 722,
            611, 722, 611, 500, 556, 722, 611, 833, 611, 556, 556, 389, 278, 389, 422, 500,
            333, 500, 500, 444, 500, 444, 278, 500, 500, 278, 278, 444, 278, 722, 500, 500,
            500, 500, 389, 389, 278, 500, 444, 667, 444, 444, 389, 400, 275, 400, 541, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            250, 389, 500, 500, 500, 500, 275, 500, 333, 760, 276, 500, 675, 333, 760, 333,
            400, 675, 300, 300, 333, 500, 523, 250, 333, 300, 310, 500, 750, 750, 750, 500,
            611, 611, 611, 611, 611, 611, 889, 667, 611, 611, 611, 611, 333, 333, 333, 333,
            722, 667, 722, 722, 722, 722, 722, 675, 722, 722, 722, 722, 722, 556, 611, 500,
            500, 500, 500, 500, 500, 500, 667, 444, 444, 444, 444, 444, 278, 278, 278, 278,
            500, 500, 500, 500, 500, 500, 500, 675, 500, 500, 500, 500, 500, 444, 500, 444
        };

        // Times-BoldItalic: widths for characters 32-255 (Latin-1), 1/1000 em
        private static readonly short[] TimesBoldItalic = {
            250, 389, 555, 500, 500, 833, 778, 278, 333, 333, 500, 570, 250, 333, 250, 278,
            500, 500, 500, 500, 500, 500, 500, 500, 500, 500, 333, 333, 570, 570, 570, 500,
            832, 667, 667, 667, 722, 667, 667, 722, 778, 389, 500, 667, 611, 889, 722, 722,
            611, 722, 667, 556, 611, 722, 667, 889, 667, 611, 611, 333, 278, 333, 570, 500,
            333, 500, 500, 444, 500, 444, 333, 500, 556, 278, 278, 500, 278, 778, 556, 500,
            500, 500, 389, 389, 278, 556, 444, 667, 500, 444, 389, 348, 220, 348, 570, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761, 761,
            250, 389, 500, 500, 500, 500, 220, 500, 333, 747, 266, 500, 606, 333, 747, 333,
            400, 570, 300, 300, 333, 576, 500, 250, 333, 300, 300, 500, 750, 750, 750, 500,
            667, 667, 667, 667, 667, 667, 944, 667, 667, 667, 667, 667, 389, 389, 389, 389,
            722, 722, 722, 722, 722, 722, 722, 570, 722, 722, 722, 722, 722, 611, 611, 500,
            500, 500, 500, 500, 500, 500, 722, 444, 444, 444, 444, 444, 278, 278, 278, 278,
            500, 556, 500, 500, 500, 500, 500, 570, 500, 556, 556, 556, 556, 444, 500, 444
        };
    }
}
