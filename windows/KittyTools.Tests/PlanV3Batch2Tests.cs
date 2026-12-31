using KittyTools.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KittyTools.Tests;

[TestClass]
public sealed class UploadHashTests
{
    [TestMethod]
    public void HmacAndShaAreLowercaseHex()
    {
        Assert.AreEqual(
            "8b5f48702995c1598c573db1e21866a9b825d4a794d169d7060a03605796360b",
            SigV4.HmacHex("secret"u8.ToArray(), "message"));
        Assert.AreEqual(
            "6186b9a6bb71c680cad0eabad38447c21c35e35fb4b8028cea6178c211d1cbfe",
            SigV4.Sha256Hex("appKey中文测试abcdef"));
    }
}

[TestClass]
public sealed class WordLookupTests
{
    [TestMethod]
    public void SingleWords()
    {
        Assert.IsTrue(WordLookup.IsWord("swift"));
        Assert.IsTrue(WordLookup.IsWord("well-known"));
        Assert.IsTrue(WordLookup.IsWord("don't"));
        Assert.IsTrue(WordLookup.IsWord("雨"));
        Assert.IsTrue(WordLookup.IsWord("日本語"));
        Assert.IsTrue(WordLookup.IsWord("안녕"));
    }

    [TestMethod]
    public void SentencesAndSentencesWithPunctuationAreNot()
    {
        // 第四轮体检 U2（mac 同一条）：2–3 个词的短语走普通翻译、能替换原文；Windows 没有系统词典，不再按词组查词。
        Assert.IsFalse(WordLookup.IsWord("look up"));
        Assert.IsFalse(WordLookup.IsWord("a piece of"));
        Assert.IsFalse(WordLookup.IsWord("Sign in"));
        Assert.IsFalse(WordLookup.IsWord("Privacy Policy"));
        Assert.IsFalse(WordLookup.IsWord("-run"));
        Assert.IsFalse(WordLookup.IsWord("this is a longer sentence"));
        Assert.IsFalse(WordLookup.IsWord("hello, world"));
        Assert.IsFalse(WordLookup.IsWord("你好，世界"));
        Assert.IsFalse(WordLookup.IsWord("12345"));
        Assert.IsFalse(WordLookup.IsWord("这是一句比较长的话"));
        Assert.IsFalse(WordLookup.IsWord(null));
        Assert.IsFalse(WordLookup.IsWord("   "));
    }
}

[TestClass]
public sealed class HistoryExportTests
{
    /// <summary>和 mac 的 exportCSVAndAnkiTSV 同一组输入、同样的输出（PLAN-v9-translate B12）。</summary>
    [TestMethod]
    public void CsvAndAnkiTsvMatchMac()
    {
        var shanghai = TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var entry = new HistoryRow("say \"hi\", ok\r\nline2", "-ing\t<b>&", "zh-Hans", "智谱", 0, true);
        var csv = HistoryExport.Csv(new[] { entry }, shanghai);
        StringAssert.StartsWith(csv, "原文,译文,目标语言,服务,时间,收藏\r\n");
        StringAssert.Contains(csv, "\"say \"\"hi\"\", ok\r\nline2\",");
        StringAssert.Contains(csv, ",'-ing\t<b>&,");
        StringAssert.Contains(csv, ",简体中文,智谱,");
        StringAssert.EndsWith(csv, ",1970-01-01 08:00:00,是\r\n");

        var tsv = HistoryExport.AnkiTsv(new[]
        {
            entry,
            new HistoryRow("# Getting Started", "a\rb\u2028c", "zh-Hans", string.Empty, 0, false),
        });
        Assert.AreEqual(
            "#separator:tab\n#html:true\n" +
            "\"say \"\"hi\"\", ok<br>line2\"\t-ing &lt;b&gt;&amp;\n" +
            "\"# Getting Started\"\ta<br>b<br>c\n",
            tsv);
    }
}

[TestClass]
public sealed class RetentionHistoryTests
{
    [TestMethod]
    public void HistoryRowTimeIsLocalMinutes()
    {
        var created = new DateTimeOffset(2026, 10, 25, 8, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        var text = HistoryExport.Time(created);
        StringAssert.StartsWith(text, "2026-10-25 ");
        StringAssert.Contains(text, ":");
    }
}
