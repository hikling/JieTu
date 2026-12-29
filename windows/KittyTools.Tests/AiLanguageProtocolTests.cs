// 纯 AI 语种自动识别与 AI 识图翻译协议单测：覆盖流式分片、小语种、兜底透传、图片识字翻译结构化输出。
using KittyTools.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KittyTools.Tests;

[TestClass]
public sealed class AiLanguageProtocolTests
{
    [TestMethod]
    public void ParsesStreamingLangHeaderTokenByTokenWithoutLeakingTag()
    {
        const string full = "[[lang:ja->zh-Hans]]\n你好，世界！";
        AiDetectedLanguage? seen = null;
        for (var len = 1; len <= full.Length; len++)
        {
            var chunk = full[..len];
            var parsed = AiLanguageProtocol.ParseTextStreaming(chunk, final: len == full.Length);
            Assert.IsFalse(parsed.Visible.Contains("[[lang"), $"Tag leaked at len={len}: {parsed.Visible}");
            if (parsed.Detected is not null)
            {
                seen = parsed.Detected;
            }
        }

        Assert.IsNotNull(seen);
        Assert.AreEqual(Lang.Ja, seen.Source);
        Assert.AreEqual(Lang.ZhHans, seen.Target);
        var finalParsed = AiLanguageProtocol.ParseTextStreaming(full, final: true);
        Assert.AreEqual("你好，世界！", finalParsed.Visible);
    }

    [TestMethod]
    public void ParsesFixedTargetHeaderAndExoticLanguages()
    {
        var french = AiLanguageProtocol.ParseTextStreaming("[[lang:fr]]\n你好", final: true);
        Assert.AreEqual(Lang.Fr, french.Detected?.Source);
        Assert.IsNull(french.Detected?.Target);
        Assert.AreEqual("你好", french.Visible);

        var persian = AiLanguageProtocol.ParseTextStreaming("[[lang:fa->zh-Hans]]\n你好", final: true);
        Assert.IsNull(persian.Detected?.Source);
        Assert.AreEqual("fa", persian.Detected?.SourceRaw);
        Assert.AreEqual(Lang.ZhHans, persian.Detected?.Target);
        Assert.AreEqual("波斯语", persian.Detected?.DisplaySourceTitle());
        Assert.AreEqual("你好", persian.Visible);

        var fullName = AiLanguageProtocol.ParseTextStreaming("[[lang:German->Simplified Chinese]]\n早上好", final: true);
        Assert.AreEqual(Lang.De, fullName.Detected?.Source);
        Assert.AreEqual(Lang.ZhHans, fullName.Detected?.Target);
        Assert.AreEqual("早上好", fullName.Visible);
    }

    [TestMethod]
    public void PassesThroughVerbatimWhenModelOmitsHeaderOrUsesNormalBrackets()
    {
        var plain = AiLanguageProtocol.ParseTextStreaming("你好世界", final: false);
        Assert.IsNull(plain.Detected);
        Assert.IsFalse(plain.PendingHeader);
        Assert.AreEqual("你好世界", plain.Visible);

        var bracketed = AiLanguageProtocol.ParseTextStreaming("[注意] 这里有括号", final: false);
        Assert.IsNull(bracketed.Detected);
        Assert.IsFalse(bracketed.PendingHeader);
        Assert.AreEqual("[注意] 这里有括号", bracketed.Visible);

        var brokenFinal = AiLanguageProtocol.ParseTextStreaming("[[lang:unclosed", final: true);
        Assert.IsNull(brokenFinal.Detected);
        Assert.AreEqual("[[lang:unclosed", brokenFinal.Visible);
    }

    [TestMethod]
    public void ParsesVisionStreamingOutputCleanly()
    {
        const string full = "[[lang:ko->zh-Hans]]\n[[src]]\n안녕하세요\n반갑습니다\n[[/src]]\n[[dst]]\n你好\n很高兴见到你";
        for (var len = 1; len <= full.Length; len++)
        {
            var res = AiLanguageProtocol.ParseVisionStreaming(full[..len], final: len == full.Length);
            Assert.IsFalse(res.Translation.Contains("[[src"), $"src tag leaked at len={len}");
            Assert.IsFalse(res.Translation.Contains("[[dst"), $"dst tag leaked at len={len}");
        }

        var done = AiLanguageProtocol.ParseVisionStreaming(full, final: true);
        Assert.AreEqual(Lang.Ko, done.Detected?.Source);
        Assert.AreEqual(Lang.ZhHans, done.Detected?.Target);
        Assert.IsTrue(done.SourceComplete);
        Assert.AreEqual("안녕하세요\n반갑습니다", done.SourceText);
        Assert.AreEqual("你好\n很高兴见到你", done.Translation);
        Assert.IsFalse(done.NoText);
    }

    [TestMethod]
    public void ParsesVisionNoTextAndFallbackWithoutTags()
    {
        var noText = AiLanguageProtocol.ParseVisionStreaming("[[notext]]", final: true);
        Assert.IsTrue(noText.NoText);
        Assert.AreEqual(string.Empty, noText.Translation);

        var fallback = AiLanguageProtocol.ParseVisionStreaming("这是一段直接返回的译文", final: true);
        Assert.IsFalse(fallback.NoText);
        Assert.AreEqual("这是一段直接返回的译文", fallback.Translation);
    }

    [TestMethod]
    public void PromptsIncludeMandatoryHeaderAfterExtraPrompt()
    {
        var prompt = AiLanguageProtocol.BuildTextSystemPrompt(
            fixedSource: null,
            target: Lang.ZhHans,
            detectLanguage: true,
            autoTarget: true,
            firstLanguage: Lang.ZhHans,
            secondLanguage: Lang.En,
            isWord: false,
            explains: false,
            extraPrompt: "风格偏口语");
        StringAssert.Contains(prompt, "[[lang:<source_code>-><target_code>]]");
        Assert.IsTrue(prompt.IndexOf("风格偏口语", System.StringComparison.Ordinal) <
                      prompt.IndexOf("MANDATORY OUTPUT FORMAT", System.StringComparison.Ordinal));
    }
}
