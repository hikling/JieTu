// AiOverlayProtocol 与 JieTuUpdateRules 核心单测。
using KittyTools.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KittyTools.Tests;

[TestClass]
public sealed class AiOverlayAndUpdateTests
{
    [TestMethod]
    public void ParsesAiOverlayJsonWithAndWithoutMarkdownFence()
    {
        const string fenced = """
            ```json
            {
              "lang": "ja",
              "target": "zh-Hans",
              "blocks": [
                {"l": 50, "t": 100, "r": 800, "b": 300, "lines": 2, "src": "日本語のテスト", "dst": "日语测试"},
                {"l": 100, "t": 500, "r": 400, "b": 600, "lines": 1, "src": "インストール", "dst": "立即安装"}
              ]
            }
            ```
            """;

        var parsed = AiOverlayProtocol.ParseOverlayResponse(fenced);
        Assert.IsNotNull(parsed);
        Assert.AreEqual(Lang.Ja, parsed.Detected?.Source);
        Assert.AreEqual(Lang.ZhHans, parsed.Detected?.Target);
        Assert.AreEqual(2, parsed.Blocks.Count);
        Assert.AreEqual("日语测试", parsed.Blocks[0].Translation);
        Assert.AreEqual(2, parsed.Blocks[0].Lines);
        Assert.AreEqual("立即安装", parsed.Blocks[1].Translation);
    }

    [TestMethod]
    public void SnapsOverlayBoxToActualInkPixels()
    {
        const int w = 200;
        const int h = 100;
        var bgra = new byte[w * h * 4];
        // Pure white background (255,255,255)
        Array.Fill(bgra, (byte)255);
        // Draw dark text block at top-left (30..150, 25..45)
        for (var y = 25; y < 45; y++)
        {
            for (var x = 30; x < 150; x++)
            {
                var offset = (y * w + x) * 4;
                bgra[offset] = 20;
                bgra[offset + 1] = 20;
                bgra[offset + 2] = 20;
            }
        }

        var pixels = new OverlayPixels(bgra, w, h, w * 4);
        var result = new AiOverlayResult(
            new AiDetectedLanguage(Lang.En, "en", Lang.ZhHans),
            new[] { new AiOverlayBlock(100, 150, 820, 550, 1, "Hello World", "你好世界") });

        var segments = AiOverlayProtocol.BuildSegments(result, pixels);
        Assert.AreEqual(1, segments.Count);
        var box = segments[0].Segment.Box;
        // Snapped tightly near x=28..152, width ~124
        Assert.IsTrue(box.MinX >= 25 && box.MinX <= 32, $"MinX={box.MinX}");
        Assert.IsTrue(box.Width >= 118 && box.Width <= 130, $"Width={box.Width}");
        Assert.AreEqual("你好世界", segments[0].Translation);
    }

    [TestMethod]
    public void UpdateRulesDetectsNewerVersionAndEnforcesTrust()
    {
        Assert.IsTrue(JieTuUpdateRules.CompareVersions("1.3.0", "1.2.0") > 0);
        Assert.AreEqual(0, JieTuUpdateRules.CompareVersions("v1.2.0", "1.2.0"));
        Assert.IsTrue(JieTuUpdateRules.CompareVersions("1.1.9", "1.2.0") < 0);

        Assert.IsTrue(JieTuUpdateRules.IsTrustedDownloadUrl("https://github.com/hikling/JieTu/releases/download/v1.3.0/JieTu-1.3.0-windows-x64-setup.exe"));
        Assert.IsFalse(JieTuUpdateRules.IsTrustedDownloadUrl("https://evil.com/hikling/JieTu/releases/download/v1.3.0/JieTu-1.3.0-windows-x64-setup.exe"));
        Assert.IsFalse(JieTuUpdateRules.IsTrustedDownloadUrl("http://github.com/hikling/JieTu/releases/download/v1.3.0/JieTu-1.3.0-windows-x64-setup.exe"));

        const string json = """
            {
              "tag_name": "v1.3.0",
              "draft": false,
              "prerelease": false,
              "html_url": "https://github.com/hikling/JieTu/releases/tag/v1.3.0",
              "body": "### JieTu v1.3.0\n优化截图翻译与设置流畅度",
              "assets": [
                {
                  "name": "JieTu-1.3.0-windows-x64-setup.exe",
                  "size": 25952256,
                  "browser_download_url": "https://github.com/hikling/JieTu/releases/download/v1.3.0/JieTu-1.3.0-windows-x64-setup.exe"
                }
              ]
            }
            """;

        var newer = JieTuUpdateRules.ParseIfNewer(json, "1.2.0");
        Assert.IsNotNull(newer);
        Assert.AreEqual("1.3.0", newer.Version);
        Assert.AreEqual("JieTu-1.3.0-windows-x64-setup.exe", newer.FileName);
        Assert.AreEqual(25952256, newer.SizeBytes);
        StringAssert.Contains(newer.Summary, "优化截图翻译");

        Assert.IsNull(JieTuUpdateRules.ParseIfNewer(json, "1.3.0"));
        Assert.IsNull(JieTuUpdateRules.ParseIfNewer(json, "1.4.0"));
    }
}
