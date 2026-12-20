using FCES.Models.Admin;
using FCES.Services.Pdf;
using Microsoft.Extensions.Options;

namespace FCES.Services
{
    /// <summary>Creates certificate PDFs (A4 landscape) from the selected template.</summary>
    public interface ICertificatePdfGenerator
    {
        byte[] Generate(CertificatePdfData data);
    }

    public sealed class CertificatePdfGenerator : ICertificatePdfGenerator
    {
        private const string Navy = "#03181A";
        private const string Brand = "#C13D63";
        private const string Gold = "#B8932E";
        private const string Text = "#1F2A37";
        private const string Muted = "#6B7280";

        private readonly IWebHostEnvironment _env;
        private readonly CompanyOptions _company;
        private readonly CertificateOptions _options;
        private readonly ILogger<CertificatePdfGenerator> _logger;

        public CertificatePdfGenerator(IWebHostEnvironment env, IOptions<CompanyOptions> company,
                                       IOptions<CertificateOptions> options, ILogger<CertificatePdfGenerator> logger)
        {
            _env = env;
            _company = company.Value;
            _options = options.Value;
            _logger = logger;
        }

        public byte[] Generate(CertificatePdfData d)
        {
            var pdf = SimplePdfDocument.A4Landscape();
            if (d.TemplateCode == CertificateTemplates.Modern) DrawModern(pdf, d);
            else DrawClassic(pdf, d);

            if (d.IsPreview)
            {
                pdf.Text(pdf.Width / 2, 40, "PREVIEW - NOT A VALID CERTIFICATE", PdfFont.HelveticaBold, 9, "#DC2626", PdfAlign.Center, 1.5);
            }
            return pdf.ToBytes();
        }

        // ================================================================ CLASSIC

        private void DrawClassic(SimplePdfDocument pdf, CertificatePdfData d)
        {
            double W = pdf.Width, H = pdf.Height, cx = W / 2;

            pdf.FillRect(0, 0, W, H, "#FFFDF6");
            // frame: navy band, gold lines
            pdf.StrokeRect(14, 14, W - 28, H - 28, Navy, 10);
            pdf.StrokeRect(26, 26, W - 52, H - 52, Gold, 1.6);
            pdf.StrokeRect(31, 31, W - 62, H - 62, Gold, 0.5);
            // corner ornaments
            foreach (var (px, py, sx, sy) in new[] { (31.0, 31.0, 1, 1), (W - 31, 31.0, -1, 1), (31.0, H - 31, 1, -1), (W - 31, H - 31, -1, -1) })
            {
                pdf.FillPolygon(Brand, (px, py), (px + sx * 46, py), (px, py + sy * 46));
                pdf.FillPolygon(Gold, (px + sx * 50, py), (px + sx * 56, py), (px, py + sy * 56), (px, py + sy * 50));
            }

            // header: logo + company
            double y = H - 52;
            byte[]? logo = LoadJpeg(_company.LogoPath);
            if (logo != null)
            {
                var (lw, lh) = SimplePdfDocument.JpegSize(logo);
                double h = 54, w = h * lw / lh;
                pdf.Image(logo, cx - w / 2, y - h, w, h);
                y -= h + 16;
            }
            else y -= 10;

            pdf.Text(cx, y, d.CompanyName.ToUpperInvariant(), PdfFont.HelveticaBold, 12, Navy, PdfAlign.Center, 1.6);
            y -= 44;

            pdf.Text(cx, y, "CERTIFICATE", PdfFont.TimesBold, 40, Navy, PdfAlign.Center, 6);
            y -= 28;
            string sub = d.CertificateName;
            double subSize = pdf.FitFontSize(sub, PdfFont.TimesItalic, 20, 12, 560);
            pdf.Text(cx, y, sub, PdfFont.TimesItalic, subSize, Gold, PdfAlign.Center);
            y -= 14;
            pdf.Line(cx - 70, y, cx + 70, y, Gold, 1);
            y -= 30;

            pdf.Text(cx, y, "This is to certify that", PdfFont.TimesItalic, 15, Text, PdfAlign.Center);
            y -= 42;
            double nameSize = pdf.FitFontSize(d.StudentName, PdfFont.TimesBoldItalic, 36, 18, 600);
            pdf.Text(cx, y, d.StudentName, PdfFont.TimesBoldItalic, nameSize, Brand, PdfAlign.Center);
            y -= 12;
            pdf.Line(cx - 220, y, cx + 220, y, Navy, 0.8);
            y -= 26;

            pdf.Text(cx, y, "has successfully completed the course", PdfFont.TimesItalic, 15, Text, PdfAlign.Center);
            y -= 26;
            double courseSize = pdf.FitFontSize(d.CourseName, PdfFont.HelveticaBold, 19, 11, 620);
            pdf.Text(cx, y, d.CourseName, PdfFont.HelveticaBold, courseSize, Navy, PdfAlign.Center);
            y -= 22;

            if (!string.IsNullOrWhiteSpace(d.Description))
                pdf.TextWrapped(cx, y, 560, d.Description!, PdfFont.TimesRoman, 11.5, Muted, PdfAlign.Center, 15, maxLines: 2);

            DrawFooterBlock(pdf, d, 92, W - 76, 66, Navy);
        }

        // ================================================================ MODERN

        private void DrawModern(SimplePdfDocument pdf, CertificatePdfData d)
        {
            double W = pdf.Width, H = pdf.Height;
            const double band = 190;

            pdf.FillRect(0, 0, W, H, "#FFFFFF");
            pdf.FillRect(0, 0, band, H, Navy);
            pdf.FillRect(band, 0, 6, H, Brand);
            pdf.FillPolygon("#0A2A2E", (0, 0), (band, 0), (0, 150));
            pdf.FillPolygon(Brand, (W, H), (W - 120, H), (W, H - 120));
            pdf.FillPolygon(Gold, (W - 130, H), (W - 124, H), (W, H - 124), (W, H - 130));

            // side band: logo in a white circle + short name
            double bcx = band / 2;
            pdf.FillCircle(bcx, H - 110, 58, "#FFFFFF");
            byte[]? logo = LoadJpeg(_company.LogoPath);
            if (logo != null)
            {
                var (lw, lh) = SimplePdfDocument.JpegSize(logo);
                double h = 62, w = h * lw / lh;
                pdf.Image(logo, bcx - w / 2, H - 110 - h / 2, w, h);
            }
            pdf.Text(bcx, H - 200, d.CompanyShortName, PdfFont.HelveticaBold, 26, "#FFFFFF", PdfAlign.Center, 4);
            double ty = H - 222;
            foreach (var line in pdf.WrapText(d.CompanyName.ToUpperInvariant(), PdfFont.Helvetica, 8.5, band - 36))
            {
                pdf.Text(bcx, ty, line, PdfFont.Helvetica, 8.5, "#C7D2D4", PdfAlign.Center, 0.6);
                ty -= 12;
            }

            // content
            double x = band + 56, right = W - 60, y = H - 92;
            pdf.Text(x, y, "CERTIFICATE", PdfFont.HelveticaBold, 38, Navy, PdfAlign.Left, 5);
            y -= 28;
            // keep clear of the decorative corner (top right)
            string subtitle = d.CertificateName.ToUpperInvariant();
            double subWidth = right - x - 80;
            double subSpacing = 2.5;
            double subSize = pdf.FitFontSize(subtitle, PdfFont.Helvetica, 15, 8, subWidth, subSpacing);
            if (SimplePdfDocument.MeasureText(subtitle, PdfFont.Helvetica, subSize) + subSpacing * subtitle.Length > subWidth)
            {
                subSpacing = 0.8;
                subSize = pdf.FitFontSize(subtitle, PdfFont.Helvetica, 13, 8, subWidth, subSpacing);
            }
            pdf.Text(x, y, subtitle, PdfFont.Helvetica, subSize, Brand, PdfAlign.Left, subSpacing);
            y -= 16;
            pdf.FillRect(x, y, 70, 3, Gold);
            y -= 44;

            pdf.Text(x, y, "PROUDLY PRESENTED TO", PdfFont.HelveticaBold, 10, Muted, PdfAlign.Left, 2);
            y -= 40;
            double nameSize = pdf.FitFontSize(d.StudentName, PdfFont.TimesBold, 38, 18, right - x);
            pdf.Text(x, y, d.StudentName, PdfFont.TimesBold, nameSize, Navy);
            y -= 14;
            pdf.Line(x, y, right, y, "#D1D5DB", 0.8);
            y -= 26;

            pdf.Text(x, y, "for successfully completing the course", PdfFont.Helvetica, 13, Text);
            y -= 24;
            double courseSize = pdf.FitFontSize(d.CourseName, PdfFont.HelveticaBold, 19, 11, right - x);
            pdf.Text(x, y, d.CourseName, PdfFont.HelveticaBold, courseSize, Brand);
            y -= 22;
            if (!string.IsNullOrWhiteSpace(d.Description))
                pdf.TextWrapped(x, y, right - x, d.Description!, PdfFont.Helvetica, 10.5, Muted, PdfAlign.Left, 14, maxLines: 3);

            DrawFooterBlock(pdf, d, x, right, 52, Navy);
        }

        // ================================================================ shared bottom block

        /// <summary>Certificate details (left), QR code (middle), signature (right).</summary>
        private void DrawFooterBlock(SimplePdfDocument pdf, CertificatePdfData d, double left, double right, double baseY, string color)
        {
            // details
            double y = baseY + 62;
            void Detail(string label, string value)
            {
                pdf.Text(left, y, label, PdfFont.HelveticaBold, 8, Muted, PdfAlign.Left, 1);
                pdf.Text(left, y - 12, value, PdfFont.HelveticaBold, 10.5, color);
                y -= 30;
            }
            Detail("CERTIFICATE NO.", d.CertificateNo);
            Detail("ISSUE DATE", d.IssueDate.ToString("dd MMM yyyy"));
            Detail("VALIDITY", $"{d.ValidFrom:dd MMM yyyy}  to  {d.ValidTo:dd MMM yyyy}");

            // positions: signature on the right, stamp to its left, QR code centred in the free space
            double sx = right - 90;
            double stampLeft = sx - 150;
            double detailsRight = left + 175;
            double mid = (detailsRight + stampLeft) / 2;

            // QR code (verification)
            if (!string.IsNullOrEmpty(d.VerificationUrl))
            {
                try
                {
                    var qr = QrCode.Encode(d.VerificationUrl);
                    double size = 74, module = size / (qr.Size + 8);
                    double qx = mid - size / 2, qy = baseY + 4;
                    pdf.FillRect(qx, qy, size, size, "#FFFFFF");
                    for (int yy = 0; yy < qr.Size; yy++)
                        for (int xx = 0; xx < qr.Size; xx++)
                            if (qr[xx, yy])
                                pdf.FillRect(qx + (xx + 4) * module, qy + size - (yy + 5) * module, module + 0.05, module + 0.05, "#000000");
                    pdf.Text(mid, qy - 10, "Scan to verify", PdfFont.Helvetica, 7.5, Muted, PdfAlign.Center);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "QR code could not be created for {CertificateNo}", d.CertificateNo);
                }
            }

            // signature + stamp
            byte[]? stamp = LoadJpeg(_options.StampImagePath);
            if (stamp != null)
            {
                var (sw, sh) = SimplePdfDocument.JpegSize(stamp);
                double h = 64, w = h * sw / sh;
                pdf.Image(stamp, stampLeft, baseY + 4, w, h, maskLightBackground: true);
            }
            byte[]? sign = LoadJpeg(_options.SignatureImagePath);
            if (sign != null)
            {
                var (sw, sh) = SimplePdfDocument.JpegSize(sign);
                double w = 110, h = w * sh / sw;
                pdf.Image(sign, sx - w / 2, baseY + 22, w, h, maskLightBackground: true);
            }
            pdf.Line(sx - 80, baseY + 20, sx + 80, baseY + 20, color, 0.8);
            if (!string.IsNullOrWhiteSpace(d.SignatoryName))
            {
                pdf.Text(sx, baseY + 7, d.SignatoryName, PdfFont.HelveticaBold, 10, color, PdfAlign.Center);
                pdf.Text(sx, baseY - 5, d.SignatoryDesignation, PdfFont.Helvetica, 8.5, Muted, PdfAlign.Center);
            }
            else
            {
                pdf.Text(sx, baseY + 7, d.SignatoryDesignation, PdfFont.HelveticaBold, 10, color, PdfAlign.Center);
            }
        }

        private byte[]? LoadJpeg(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return null;
            try
            {
                string path = Path.GetFullPath(Path.Combine(_env.ContentRootPath, relativePath));
                if (!File.Exists(path)) return null;
                byte[] data = File.ReadAllBytes(path);
                SimplePdfDocument.JpegSize(data); // validates that it is a usable JPEG
                return data;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Certificate image {Path} could not be used", relativePath);
                return null;
            }
        }
    }
}
