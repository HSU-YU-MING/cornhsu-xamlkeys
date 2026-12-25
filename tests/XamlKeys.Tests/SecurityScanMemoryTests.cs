using XamlKeys.Core;

namespace XamlKeys.Tests;

/// <summary>量「還留著多少記憶體」的測試自己一個集合，不跟別的測試同時跑。</summary>
/// <remarks>
/// ⚠ 2026-12-25 PR #44 的 CI（windows job）在 F34 這條量到 growth 2.16、本機一直是綠的，而被量的程式（07c8241）留著的東西
///   照理是線性的（每本字典一份自己的鍵的索引，沒有別的）。原因在量法：<see cref="GC.GetTotalMemory"/> 量的是**整個行程**的堆積，
///   xUnit 又把不同的測試類別平行跑 —— 前後兩次量之間，別的執行緒上的測試剛好留著（或剛好放掉）幾 MB，
///   小的那一次（n = 100，真正留著的才一百多 KB）就被淹掉了；小的那一次被「放掉」吃成負數時，Math.Max(1, …) 還會讓比值直接爆掉。
///   時間的成長測試沒有這個問題（量的是**這條執行緒**的 CPU 時間），配置的也沒有（這條執行緒配置的位元組）——
///   只有「留著多少」沒有每條執行緒的量法，所以改成：這個集合關掉平行（xUnit 會等其他測試都跑完才單獨跑它），
///   每個大小量三次取中位數。門檻沒有動。
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RetainedMemoryCollection
{
    public const string Name = "retained memory (runs alone)";
}

[Collection(RetainedMemoryCollection.Name)]
public class SecurityScanMemoryTests
{
    [Fact]
    public void F34_a_long_merge_chain_does_not_keep_a_flattened_copy_for_every_dictionary_on_it()
    {
        // 一條 n 本的合併鏈（每本 20 個鍵），每一本都被問一次。修正前替每一本攤平它合併進來的全部鍵、一直留著：
        // 量的是查完之後**還留著**的記憶體（引擎還活著），n² 對 n。
        const int small = 100;
        var a = Median(() => Once(small));
        var b = Median(() => Once(small * 4));
        var g = Math.Log(b / a) / Math.Log(4);
        if (Environment.GetEnvironmentVariable("GROWTH_LOG") is { Length: > 0 } log)
            File.AppendAllText(log, $"retained\t{small}\t{a:0}\t{b:0}\t{g:0.00}\n");
        Assert.True(g < Growth.Quadratic - 0.5, $"growth {g:0.00} (retained {a:0} -> {b:0} bytes)");
    }

    private static double Median(Func<double> measure)
    {
        var xs = new[] { measure(), measure(), measure() };
        Array.Sort(xs);
        return xs[1];
    }

    private static double Once(int n)
    {
        var dicts = new List<ResourceDictionaryNode>();
        for (var i = 0; i < n; i++)
        {
            var d = new ResourceDictionaryNode { Id = i, File = $"d{i}.xaml", Location = new SourceLocation($"d{i}.xaml", 1), IsStandaloneFile = true };
            for (var k = 0; k < 20; k++)
                d.OwnKeys.Add(new KeyDefinition { Key = $"K{i}_{k}", Location = new SourceLocation($"d{i}.xaml", k + 1), DictionaryId = i });
            if (i > 0)
                dicts[^1].Merged.Add(new MergedReference { RawSource = d.File, Location = new SourceLocation($"d{i - 1}.xaml", 1), ResolvedDictionaryId = i });
            dicts.Add(d);
        }
        var engine = new ScopeEngine(dicts);
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 0; i < n; i++) engine.Lookup($"Missing{i}", [i], ThemeSide.Neutral);
        // 找得到的也問一次（鏈底那一本的鍵）：修正前兩種都會替被問到的那一本攤平
        for (var i = 0; i < n; i++) engine.Lookup($"K{n - 1}_0", [i], ThemeSide.Neutral);
        var after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(engine);
        return Math.Max(1, after - before);
    }
}
