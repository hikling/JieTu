using KittyTools.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KittyTools.Tests;

[TestClass]
public sealed class OverlayReadabilityTests
{
    private sealed class Font : ITextMeasure
    {
        public double Width(string text, double size) => text.Length * size * 0.6;

        public int LineCount(string text, double width, double size, OverlayCode? code)
            => text.Split('\n').Sum(line => Math.Max(1, (int)Math.Ceiling(Width(line, size) / width)));

        public (int Lines, OverlayRect Bounds, bool SplitsWord) Ink(string text, double width, double size, double pitch, bool bold)
        {
            var lines = LineCount(text, width, size, null);
            var bottom = -size * 0.1 - (lines - 1) * (pitch > 0 ? pitch : size * 1.3);
            return (lines, OverlayRect.FromEdges(0, bottom, Math.Min(width, Width(text, size)), size * 0.7), false);
        }
    }

    // 黑色笔画、白底，共两行。逻辑字面高 16，行距 24，整图按显示比例放大。
    private static OverlayPixels Original(double dpi)
    {
        var w = (int)(320 * dpi);
        var h = (int)(160 * dpi);
        var bytes = new byte[w * h * 4];
        Array.Fill(bytes, (byte)255);
        foreach (var top in new[] { 40, 64 })
        {
            for (var y = (int)(top * dpi); y < (top + 16) * dpi; y++)
            {
                for (var x = (int)(40 * dpi); x < 200 * dpi; x += (int)(8 * dpi))
                {
                    Array.Clear(bytes, (y * w + x) * 4, 3);
                    Array.Clear(bytes, (y * w + x + 1) * 4, 3);
                }
            }
        }

        return new OverlayPixels(bytes, w, h, w * 4);
    }

    private static AiOverlayResult Result(int reportedLines, int shift = 0)
        => new(null, new[] { new AiOverlayBlock(110 + shift, 230, 640, 520, reportedLines, "A first line\nand a second line", "两行文字") });

    [TestMethod]
    [DataRow(1.0)]
    [DataRow(1.25)]
    [DataRow(1.5)]
    [DataRow(2.0)]
    public void FivePassesUseOriginalInkAtEveryDisplayScale(double dpi)
    {
        var original = Original(dpi);
        var saved = original.Snapshot();
        var selection = new RectD(0, 0, 320, 160);
        var kept = new InPlaceOriginal();
        var font = new Font();
        byte[]? last = null;
        foreach (var reportedLines in new[] { 9, 1, 4, 0, int.MaxValue })
        {
            var input = new OverlayPixels(kept.OriginalFor(selection) ?? original.Bytes, original.Width, original.Height, original.Stride);
            var (segment, translated) = AiOverlayProtocol.BuildSegments(
                Result(reportedLines, reportedLines % 5), input, kept.VisionLayoutFor(selection)).Single();
            var measured = ScreenshotOverlay.Measure(segment, input);
            Assert.AreEqual(2, measured.LineCount);
            Assert.AreEqual(16 * dpi, measured.LineHeight, 0.01);
            Assert.AreEqual(24 * dpi, measured.Pitch!.Value, 0.01);
            var output = input.Snapshot();
            var layout = ScreenshotOverlay.Compose(output, new[] { segment }, new[] { translated }, font, dpi, input);
            Assert.AreEqual(0, layout.Leftovers.Count);
            var span = layout.Spans.Single().Span;
            Assert.AreEqual(20 * dpi, span.FontSize, 0.01);
            Assert.AreEqual(1, span.Scale, 0.0001);
            if (last is not null)
            {
                CollectionAssert.AreEqual(last, output.Bytes);
                Assert.AreSame(kept.VisionLayoutFor(selection)!.Single(), segment);
            }

            last = output.Bytes;
            kept.Remember(selection, 0, 0, input.Width, input.Height, input.Bytes, new[] { segment });
        }

        CollectionAssert.AreEqual(saved.Bytes, original.Bytes);
        Assert.IsFalse(saved.Bytes.SequenceEqual(last!));
        var changed = selection with { X = 1 };
        Assert.IsNull(kept.VisionLayoutFor(changed));
        Assert.IsTrue(kept.RestoreIfChanged(changed, last!, original.Width, out var restored));
        Assert.AreSame(original.Bytes, restored);
        CollectionAssert.AreEqual(original.Bytes, last!);
        Assert.IsNull(kept.VisionLayoutFor(selection));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(6)]
    [DataRow(int.MaxValue)]
    public void PixelsCorrectAnUnreliableFirstLineCountWithoutChangingLocalOcr(int reportedLines)
    {
        var original = Original(1);
        var (segment, _) = AiOverlayProtocol.BuildSegments(Result(reportedLines), original).Single();
        var corrected = ScreenshotOverlay.Measure(segment, original);
        Assert.AreEqual(2, corrected.LineCount);
        Assert.AreEqual(16d, corrected.InkHeight!.Value);
        Assert.AreEqual(segment.LineCount, ScreenshotOverlay.Measure(segment with { FromVision = false }, original).LineCount);
    }

    [TestMethod]
    public void TinyOrMovedBlocksCannotBorrowThePreviousTextBox()
    {
        var image = Original(1);
        var old = AiOverlayProtocol.BuildSegments(Result(2), image).Single().Segment;
        var tiny = new AiOverlayBlock(1, 1, 2, 2, 1, "one", "一");
        var moved = new AiOverlayBlock(700, 700, 980, 920, 1, old.Text, "新译文");
        var skipped = new List<(string Source, string Translation)>();
        var current = AiOverlayProtocol.BuildSegments(new AiOverlayResult(null, new[] { tiny, moved }), image, new[] { old }, skipped);
        Assert.AreEqual(("one", "一"), skipped.Single());
        Assert.IsTrue(current.Single().Segment.Box.MinX > old.Box.MaxX);
        Assert.AreEqual("新译文", current.Single().Translation);
    }

    [TestMethod]
    public void SourceLineBreaksAreNeverMeasuredAsOneTallGlyph()
    {
        var source = new OverlaySegment
        {
            Text = "Heading\nwith another line\nand a third", Box = new OverlayRect(20, 50, 300, 64),
            LineCount = 3, LineHeight = 16, InkHeight = 16, IsHeading = true,
        };
        var translated = ScreenshotOverlay.Layout(new[] { source }, new[] { "标题" }, 400, 160, new Font());
        Assert.AreEqual(20, translated.Spans.Single().FontSize, 0.01);
    }

    [TestMethod]
    public void RejectsIncorrectOriginalSizeBeforeChangingTheDestination()
    {
        var image = Original(1);
        var copy = image.Snapshot();
        Assert.Throws<ArgumentException>(() =>
            ScreenshotOverlay.Compose(copy, Array.Empty<OverlaySegment>(), Array.Empty<string>(), new Font(), 1, Original(2)));
        CollectionAssert.AreEqual(image.Bytes, copy.Bytes);
    }
}
