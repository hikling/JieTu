using KittyTools.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KittyTools.Tests;

[TestClass]
public sealed class PlanV49TranslateTests
{
    /// <summary>讲解卡的喇叭只读第一行译文（mac SentenceExplainTests.explanationCardsReadOnlyTheTranslation，字符串照抄）。</summary>
    [TestMethod]
    public void ExplanationCardsReadOnlyTheTranslation()
    {
        var (_, entry) = SentenceExplain.Example(Lang.ZhHans);
        Assert.AreEqual("她刚坐下，电话就又响了。", SpeechText.ForCard(entry, wordStyle: false, explanation: true));
        // 模型常不空行，第一行译文后面直接接粗体标题
        Assert.AreEqual("委员会还没决定。",
            SpeechText.ForCard("委员会还没决定。\n**重点词汇**\n- yet 还", wordStyle: false, explanation: true));
        // 有的模型先写一行标题：跳过只有标题的行
        Assert.AreEqual("如果我早知道，就早走了。",
            SpeechText.ForCard("**译文**\n如果我早知道，**就**早走了。\n**重点词汇**", wordStyle: false, explanation: true));
        Assert.AreEqual("只有一段", SpeechText.ForCard("只有一段", wordStyle: false, explanation: true));
    }

    /// <summary>截图页里就地翻只认出一个词时改走浮窗（期望值照 mac singleWordsGoToThePanel）：查词关着时不改；句子照盖。</summary>
    [TestMethod]
    public void SingleWordsGoToThePanel()
    {
        Assert.IsTrue(WordLookup.PrefersPanel("serendipity", wordMode: true, dictionary: false));
        Assert.IsTrue(WordLookup.PrefersPanel("翻译", wordMode: true, dictionary: false));
        Assert.IsTrue(WordLookup.PrefersPanel("serendipity", wordMode: false, dictionary: true), "大模型不按词典回答，开着词典服务也算");
        Assert.IsFalse(WordLookup.PrefersPanel("Open the settings to choose a service.", wordMode: true, dictionary: true));
        Assert.IsFalse(WordLookup.PrefersPanel("Sign in", wordMode: true, dictionary: true), "没有系统词典，词组照盖");
        Assert.IsFalse(WordLookup.PrefersPanel("serendipity", wordMode: false, dictionary: false));
    }

    /// <summary>顶栏胶囊里的语言名：英文的简繁中文用短说法，别的、中文界面都是全称（mac Lang.shortTitle，字照 mac 英文表）。</summary>
    [TestMethod]
    public void LanguagePillsUseShortNames()
    {
        Assert.AreEqual("简体中文", Lang.ZhHans.ShortTitle());
        Assert.AreEqual("繁体中文", Lang.ZhHant.ShortTitle());
        L10n.Start(L10n.English, Array.Empty<string>());
        try
        {
            Assert.AreEqual("Chinese", Lang.ZhHans.ShortTitle());
            Assert.AreEqual("Trad. Chinese", Lang.ZhHant.ShortTitle());
            Assert.AreEqual("Simplified Chinese", Lang.ZhHans.DisplayTitle());
            Assert.AreEqual("Japanese", Lang.Ja.ShortTitle());
        }
        finally
        {
            L10n.Start(L10n.Chinese, Array.Empty<string>());
        }
    }
}
