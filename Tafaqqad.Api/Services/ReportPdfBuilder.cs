using System.Globalization;
using QRCoder;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using Tafaqqad.Api.Dtos;
using Tafaqqad.Api.Infrastructure;

namespace Tafaqqad.Api.Services;

/// Draws an issued report as an Arabic (right to left) PDF.
/// Pure drawing: no database. The only files it reads are the photo paths it is given.
public static class ReportPdfBuilder
{
    private static readonly Color Brand = Color.FromHex("#0d6e75");
    private static readonly Color Muted = Colors.Grey.Darken1;
    private static readonly Color LineColor = Colors.Grey.Lighten2;

    private static readonly object ReadyLock = new();
    private static bool _ready;

    public static byte[] Build(ReportViewDto r, IReadOnlyDictionary<Guid, string> photoPaths,
        string? sealPath = null, string? verifyUrl = null)
    {
        EnsureReady();

        return Document.Create(doc =>
        {
            doc.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontFamily("Cairo").FontSize(11));

                page.Header().ContentFromRightToLeft().BorderBottom(2).BorderColor(Brand).PaddingBottom(8).Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text("تفقّد").FontSize(22).Bold().FontColor(Brand);
                        c.Item().Text("تقرير فحص عقار").FontSize(12).FontColor(Muted);
                    });
                    row.AutoItem().AlignLeft().Text(r.ReportNo).FontSize(12).Bold();
                });

                page.Content().ContentFromRightToLeft().PaddingVertical(12).Column(col =>
                {
                    col.Spacing(12);

                    col.Item().Element(c => InfoBlock(c, r, sealPath, verifyUrl));
                    col.Item().Element(c => ScoreBlock(c, r));

                    // L3: a land report is not a soil report
                    if (r.Notice is not null)
                        col.Item().Border(1).BorderColor(Color.FromHex("#f59e0b")).Padding(8).Text(r.Notice).Bold();

                    if (!string.IsNullOrWhiteSpace(r.Summary))
                        col.Item().Element(c => SummaryBlock(c, r.Summary));

                    if (r.AiExplanation is { } ai)
                        col.Item().Element(c => AiOverviewBlock(c, r, ai));

                    col.Item().Text("تفاصيل الفحص").FontSize(14).Bold().FontColor(Brand);
                    foreach (var section in r.Sections)
                    {
                        var explanation = r.AiExplanation?.Sections.FirstOrDefault(x => x.SectionTypeId == section.SectionTypeId);
                        col.Item().Element(c => SectionBlock(c, section, explanation, photoPaths, r.IsLand));
                    }

                    if (r.RepairCost is { } cost)
                        col.Item().Element(c => RepairCostBlock(c, cost));

                    if (r.AiExplanation is not null)
                        col.Item().Text("الشرح المفصّل في هذا التقرير أُعدّ بمساعدة الذكاء الاصطناعي اعتماداً على تقييم المهندس وملاحظاته فقط، ولا يحلّ محلّ تقييمه الفني.")
                            .FontSize(9).FontColor(Muted);
                });

                page.Footer().ContentFromRightToLeft().DefaultTextStyle(x => x.FontSize(9).FontColor(Muted)).Row(row =>
                {
                    row.RelativeItem().Text("أعدّ هذا التقرير المهندس المسؤول عن الفحص، وهو المسؤول عن التقييم الفني.");
                    row.AutoItem().Text(t =>
                    {
                        t.CurrentPageNumber();
                        t.Span("/");
                        t.TotalPages();
                    });
                });
            });
        }).GeneratePdf();
    }

    // ---------- blocks ----------

    private static void InfoBlock(IContainer c, ReportViewDto r, string? sealPath, string? verifyUrl)
    {
        c.Border(1).BorderColor(LineColor).Padding(10).Row(row =>
        {
            row.RelativeItem().Column(col =>
            {
                col.Spacing(4);
                Line(col, "المكتب", r.OfficeName);
                Line(col, "المهندس", $"{r.EngineerName} ({r.EngineerSpecialty})");
                if (!string.IsNullOrWhiteSpace(r.EngineerSyndicateNo))
                    Line(col, "رقم النقابة", r.EngineerSyndicateNo);
                Line(col, "تاريخ الفحص", r.InspectionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (r.IssuedAt is DateTime issued)
                    Line(col, "تاريخ إصدار التقرير", JordanDay(issued).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Line(col, "العقار", PropertyDetails(r.Property));
                Line(col, "العنوان", r.Property.Address);
            });

            // S2: the office seal, beside the office and engineer names
            if (sealPath is not null)
            {
                row.ConstantItem(100).PaddingRight(8).AlignMiddle().Column(s =>
                {
                    s.Item().Height(90).AlignCenter().Image(sealPath).FitArea();
                    s.Item().AlignCenter().Text("ختم المكتب").FontSize(8).FontColor(Muted);
                });
            }

            // V3: scan it (or click it on a screen) to confirm the report on the website
            if (verifyUrl is not null)
            {
                row.ConstantItem(100).PaddingRight(8).AlignMiddle().Column(q =>
                {
                    q.Item().Height(90).AlignCenter().Hyperlink(verifyUrl).Image(QrPng(verifyUrl)).FitArea();
                    q.Item().AlignCenter().Text("امسح للتحقق من التقرير").FontSize(8).FontColor(Muted);
                });
            }
        });
    }

    // A PNG made in memory. Level M still scans when about 15% of the code is dirty or badly printed.
    private static byte[] QrPng(string text)
    {
        using var data = QRCodeGenerator.GenerateQrCode(text, QRCodeGenerator.ECCLevel.M);
        using var qr = new PngByteQRCode(data);
        return qr.GetGraphic(10);
    }

    private static void ScoreBlock(IContainer c, ReportViewDto r)
    {
        var score = r.OverallScore ?? 0;
        c.Background(Colors.Grey.Lighten4).Padding(12).Row(row =>
        {
            row.RelativeItem().AlignMiddle().Text("التقييم العام").FontSize(14).Bold();
            row.AutoItem().Text($"{score}/100").FontSize(26).Bold().FontColor(ScoreColor(score));
        });
    }

    /// K3: the total of the engineer's rough repair costs, always with its notice.
    private static void RepairCostBlock(IContainer c, RepairCostSummaryDto cost)
    {
        c.Background(Colors.Grey.Lighten4).Padding(12).Column(col =>
        {
            col.Spacing(4);
            col.Item().Row(row =>
            {
                row.RelativeItem().AlignMiddle().Text("مجموع كلفة الإصلاح التقريبية").FontSize(13).Bold();
                row.AutoItem().Text(CostRange(cost.Min, cost.Max)).FontSize(14).Bold();
            });
            col.Item().Text(cost.Notice).FontSize(9).FontColor(Muted);
        });
    }

    private static void SummaryBlock(IContainer c, string summary)
    {
        c.Column(col =>
        {
            col.Spacing(4);
            col.Item().Text("ملخص المهندس").FontSize(13).Bold();
            col.Item().Text(summary);
        });
    }

    /// The AI's overall explanation and the sections that need action, most urgent first.
    private static void AiOverviewBlock(IContainer c, ReportViewDto r, AiExplanationDto ai)
    {
        c.Column(col =>
        {
            col.Spacing(6);
            col.Item().Text("نظرة عامة مبسّطة").FontSize(13).Bold();
            col.Item().Text(ai.Overview);

            if (ai.Priorities.Count > 0)
            {
                col.Item().PaddingTop(4).Text("الأولويات والتوصيات").FontSize(13).Bold();
                foreach (var p in ai.Priorities)
                {
                    var name = r.Sections.FirstOrDefault(s => s.SectionTypeId == p.SectionTypeId)?.NameAr ?? string.Empty;
                    var (label, color) = UrgencyStyle(p.Urgency);
                    col.Item().Row(row =>
                    {
                        row.AutoItem().Background(color).PaddingHorizontal(8).PaddingVertical(2)
                            .Text(label).FontSize(10).Bold().FontColor(Colors.White);
                        row.ConstantItem(8);
                        row.RelativeItem().Text(t =>
                        {
                            t.Span($"{name}: ").Bold();
                            t.Span(p.Reason);
                        });
                    });
                }
            }
        });
    }

    private static void SectionBlock(IContainer c, ReportSectionDto s, AiSectionExplanationDto? ai,
        IReadOnlyDictionary<Guid, string> photoPaths, bool isLand)
    {
        var (label, color) = RatingStyle(s.Rating, isLand);

        c.Border(1).BorderColor(LineColor).Padding(10).Column(col =>
        {
            col.Spacing(6);

            col.Item().Row(row =>
            {
                row.RelativeItem().Text(s.NameAr).FontSize(13).Bold();
                row.AutoItem().Background(color).PaddingHorizontal(8).PaddingVertical(2)
                    .Text(label).Bold().FontColor(Colors.White);
            });

            if (!string.IsNullOrWhiteSpace(s.Notes))
                col.Item().Text(s.Notes);

            // K3: only what the engineer wrote himself
            if (s.RepairCostMin is int min && s.RepairCostMax is int max)
                Line(col, "كلفة الإصلاح التقريبية", CostRange(min, max));

            // The section's own photos come before the items, so they don't look like the last item's
            var itemPhotoIds = s.Items.SelectMany(i => i.Photos).Select(p => p.Id).ToHashSet();
            PhotoRows(col, s.Photos.Where(p => !itemPhotoIds.Contains(p.Id)), photoPaths);

            // The checklist items and the engineer's extra problems, each with its own note and photos
            foreach (var item in s.Items)
            {
                var (itemLabel, itemColor) = RatingStyle(item.Rating, isLand);
                col.Item().BorderTop(1).BorderColor(LineColor).PaddingTop(4).Column(ic =>
                {
                    ic.Spacing(3);
                    ic.Item().Row(row =>
                    {
                        row.RelativeItem().Text(item.NameAr).SemiBold();
                        row.AutoItem().Text(itemLabel).FontSize(10).Bold().FontColor(itemColor);
                    });
                    if (!string.IsNullOrWhiteSpace(item.Notes))
                        ic.Item().Text(item.Notes).FontColor(Muted);
                    PhotoRows(ic, item.Photos, photoPaths);
                });
            }

            // The AI's explanation of what the engineer wrote (the engineer's own text stays above, unchanged)
            if (ai is not null)
            {
                var (urgencyLabel, urgencyColor) = UrgencyStyle(ai.Urgency);
                col.Item().Background(Colors.Grey.Lighten4).Padding(8).Column(ac =>
                {
                    ac.Spacing(4);
                    ac.Item().Row(row =>
                    {
                        row.RelativeItem().Text("الشرح المفصّل").Bold().FontColor(Brand);
                        row.AutoItem().Text(urgencyLabel).FontSize(10).Bold().FontColor(urgencyColor);
                    });
                    if (!string.IsNullOrWhiteSpace(ai.Explanation)) ac.Item().Text(ai.Explanation);
                    if (!string.IsNullOrWhiteSpace(ai.Meaning))
                        ac.Item().Text(t => { t.Span("ماذا يعني لك: ").Bold(); t.Span(ai.Meaning); });
                    if (!string.IsNullOrWhiteSpace(ai.Action))
                        ac.Item().Text(t => { t.Span("الإجراء المقترح: ").Bold(); t.Span(ai.Action); });
                });
            }
        });
    }

    private static void PhotoRows(ColumnDescriptor col, IEnumerable<ReportPhotoDto> photos,
        IReadOnlyDictionary<Guid, string> photoPaths)
    {
        // Only photos whose file is really there (a missing file is skipped, never fails the PDF)
        var shown = photos.Where(p => photoPaths.ContainsKey(p.Id)).ToList();
        foreach (var chunk in shown.Chunk(3))
        {
            col.Item().Row(row =>
            {
                row.Spacing(8);
                foreach (var p in chunk)
                {
                    row.RelativeItem().Column(pc =>
                    {
                        pc.Item().Height(110).Image(photoPaths[p.Id]).FitArea();
                        if (!string.IsNullOrWhiteSpace(p.Caption))
                            pc.Item().Text(p.Caption).FontSize(9).FontColor(Muted);
                    });
                }
                for (var i = chunk.Length; i < 3; i++) row.RelativeItem();   // keeps every photo the same width
            });
        }
    }

    // ---------- helpers ----------

    private static void Line(ColumnDescriptor col, string label, string value) =>
        col.Item().Text(t =>
        {
            t.Span($"{label}: ").Bold();
            t.Span(value);
        });

    // "from .. to .." in words: a dash between two numbers can be read backwards in Arabic
    private static string CostRange(int min, int max) =>
        min == max ? $"حوالي {Num(min)} دينار" : $"من {Num(min)} إلى {Num(max)} دينار";

    private static string PropertyDetails(BookingPropertyDto p)
    {
        var parts = new List<string> { $"{PropertyTypeAr(p.Type)} {Num(p.AreaM2)} م²" };
        if (p.Floor is int floor) parts.Add($"الطابق {Num(floor)}");
        if (p.Bedrooms is int beds) parts.Add($"{Num(beds)} غرف نوم");
        if (p.Bathrooms is int baths) parts.Add($"{Num(baths)} حمامات");
        if (p.BuildingAge is int age) parts.Add($"عمر المبنى {Num(age)} سنة");
        if (p.HasParking) parts.Add("موقف سيارات");
        if (p.HasElevator) parts.Add("مصعد");
        return string.Join("، ", parts);
    }

    private static string PropertyTypeAr(string type) => type switch
    {
        "Apartment" => "شقة",
        "Villa" => "فيلا",
        "Commercial" => "عقار تجاري",
        "Land" => "أرض",
        _ => type
    };

    // Same words as the engineer's screen in the frontend
    private static (string Label, Color Color) RatingStyle(string? rating, bool isLand) => rating switch
    {
        "Ok" => ("سليم", Color.FromHex("#10b981")),
        "NeedsMaintenance" => (isLand ? "يحتاج معالجة" : "يحتاج صيانة", Color.FromHex("#f59e0b")),
        "Bad" => ("حالة سيئة", Color.FromHex("#ef4444")),
        "NotApplicable" => ("غير موجود", Colors.Grey.Medium),
        _ => ("غير مقيّم", Colors.Grey.Medium)
    };

    private static (string Label, Color Color) UrgencyStyle(string? urgency) => urgency switch
    {
        "Immediate" => ("عاجل", Color.FromHex("#ef4444")),
        "Soon" => ("قريباً", Color.FromHex("#f59e0b")),
        "Monitor" => ("للمتابعة", Color.FromHex("#0d6e75")),
        _ => ("لا يتطلب إجراءً", Color.FromHex("#10b981"))
    };

    private static Color ScoreColor(int score) =>
        score >= 75 ? Color.FromHex("#10b981")
        : score >= 50 ? Color.FromHex("#f59e0b")
        : Color.FromHex("#ef4444");

    // Invariant culture: the digits stay 0-9 whatever the server's language is
    private static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    private static string Num(int v) => v.ToString(CultureInfo.InvariantCulture);

    /// The Jordan calendar day of a UTC moment, using only JordanClock's public API.
    private static DateOnly JordanDay(DateTime utc)
    {
        var day = DateOnly.FromDateTime(utc);
        return JordanClock.StartOfDayUtc(day.AddDays(1)) <= utc ? day.AddDays(1) : day;
    }

    // License + fonts: once per process, before the first document
    private static void EnsureReady()
    {
        if (_ready) return;
        lock (ReadyLock)
        {
            if (_ready) return;

            QuestPDF.Settings.License = LicenseType.Community;

            var fontsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
            FontManager.RegisterFontFromFile(Path.Combine(fontsDir, "Cairo-Regular.ttf"));
            FontManager.RegisterFontFromFile(Path.Combine(fontsDir, "Cairo-Bold.ttf"));

            _ready = true;
        }
    }
}