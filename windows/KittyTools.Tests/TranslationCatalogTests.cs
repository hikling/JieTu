using KittyTools.Core;
using KittyTools.Core.Sync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace KittyTools.Tests;

[TestClass]
public sealed class TranslationCatalogTests
{
    [TestMethod]
    public void MenuKeepsDictionaryAndBothFreeTextServicesAlongsideGlm()
    {
        CollectionAssert.AreEqual(new[] { "zhipu", "microsoft", "youdaoDict", "bilibili" }, TranslateSession.Builtins.ToArray());
        Assert.IsFalse(TranslateSession.IsRetired("youdaoDict"));
        Assert.IsFalse(TranslateSession.IsRetired("ai"));
        Assert.IsFalse(TranslateSession.IsRetired("futureProvider"));
    }

    [TestMethod]
    public void RetiredServicesCannotReturnThroughSyncOrReplaceUserNamedAi()
    {
        var retired = new[] { "baidu", "youdao", "google", "deepl", "volcengine", "tencent", "aliyun" };
        var existing = new SyncService("ai:custom", "ai", "DeepL", true, "my-model", "https://example.org/v1", "openai", null, null);
        var old = retired.Select(kind => new SyncService(kind, kind, kind, true, null, null, null, null, null)).ToList();
        var incoming = old.ToDictionary(service => service.Id, service => (string?)ServiceSync.Service(service));
        var plan = ServiceSync.Plan(incoming, old.Append(existing).ToList(), out var error);
        Assert.IsNull(error);
        Assert.IsNotNull(plan);
        CollectionAssert.AreEqual(new[] { existing }, plan.Services);
        Assert.AreEqual(0, plan.SecretMoves.Count);
        var values = ServiceSync.Values(old.Append(existing).ToList());
        Assert.AreEqual(2, values.Count);
        Assert.AreEqual(SyncEngine.OrderValue(new[] { existing.Id }), values[SyncEngine.OrderID]);
        Assert.IsTrue(retired.All(TranslateSession.IsRetired));
    }
}
