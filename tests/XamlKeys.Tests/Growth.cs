namespace XamlKeys.Tests;

/// <summary>
/// 量「輸入變大 factor 倍，工作變大幾次方」。給資安掃描抓到的平方／指數那幾條用（2026-12-25）。
/// </summary>
/// <remarks>
/// 照 XamlA11y 的 <c>Kit.Growth</c> 抄來的（兩個 repo 之間沒有共用的測試組件），那邊踩過的細節都留著：
/// <list type="bullet">
/// <item>準備的那一段不算進去：<c>prepare</c> 收大小、回「要被計時的那一下」。</item>
/// <item>先暖機三次（分層編譯要跑幾輪才換成最佳化過的程式碼，暖機不夠會把次方壓小 —— 那正是放過平方的方向）。</item>
/// <item>小的、大的輪流跑，各取最小值：卡頓只會讓某一次變慢，最小值對雜訊是穩的。</item>
/// <item>可以只算這條執行緒用掉的 CPU（<c>threadCpu</c>），機器忙的時候牆鐘會把大的那一輪拖長。</item>
/// </list>
/// 斷言一律寫 <c>&lt; Growth.Quadratic - 餘裕</c>，量到的值寫在呼叫的地方。
/// 另外有 <see cref="Allocations"/>：量配置的位元組數而不是時間 —— 記憶體那幾條（F5、F7、F14、F34）用它，完全不受機器忙不忙影響。
/// </remarks>
internal static class Growth
{
    public const double Quadratic = 2;

    public static double Of(Func<int, Action> prepare, int small, int factor = 4, int times = 3, int warmups = 3, bool threadCpu = true)
    {
        for (var w = 0; w < warmups; w++) prepare(small)();
        double a = double.MaxValue, b = double.MaxValue;
        for (var i = 0; i < times; i++)
        {
            a = Math.Min(a, Once(small));
            b = Math.Min(b, Once(small * factor));
        }
        var g = Math.Log(b / a) / Math.Log(factor);
        if (Environment.GetEnvironmentVariable("GROWTH_LOG") is { Length: > 0 } log)
            File.AppendAllText(log, $"time\t{small}\t{a:0.000}\t{b:0.000}\t{g:0.00}\n");
        return g;

        double Once(int n)
        {
            var run = prepare(n);
            if (threadCpu)
                lock (Gate)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    // ⚠ 量的那一段不准整理記憶體（照 XamlContrast 的 Growth）。「量這條執行緒的 CPU」擋不住它：
                    //   別的測試類別平行配置的垃圾，會在這條執行緒下一次配置時被整理、算在這條執行緒頭上。
                    //   2026-12-25 PR #44：F34_review_misses 單獨跑 1.0～1.1，整套跑時偶爾跳到 1.5～2.0（大的那一輪從 22 ms 變 83 ms）。
                    var noGc = GC.TryStartNoGCRegion(240_000_000);
                    try
                    {
                        if (ThreadCpu() is { } before)
                        {
                            run();
                            return ThreadCpu()!.Value - before;
                        }
                        // 沒有執行緒 CPU 可讀的系統（macOS）也在鎖與「不准整理」裡面量（XamlContrast 的 macOS CI 踩過）
                        var wall = System.Diagnostics.Stopwatch.StartNew();
                        run();
                        return wall.Elapsed.TotalSeconds;
                    }
                    finally
                    {
                        // 區段可能已經自己結束（配置超過額度、或別的執行緒整理了記憶體），那時再 End 會丟例外
                        if (noGc && System.Runtime.GCSettings.LatencyMode == System.Runtime.GCLatencyMode.NoGCRegion)
                        {
                            try { GC.EndNoGCRegion(); }
                            catch (InvalidOperationException) { }
                        }
                    }
                }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            run();
            return clock.Elapsed.TotalSeconds;
        }
    }

    /// <summary>同樣的次方，量的是這條執行緒配置了多少位元組（決定性的，不用重跑取最小值）。</summary>
    public static double Allocations(Func<int, Action> prepare, int small, int factor = 4)
    {
        prepare(small)();   // 暖機：只建一次的表不要算在小的那一邊
        var a = Once(small);
        var b = Once(small * factor);
        var g = Math.Log(b / a) / Math.Log(factor);
        if (Environment.GetEnvironmentVariable("GROWTH_LOG") is { Length: > 0 } log)
            File.AppendAllText(log, $"alloc\t{small}\t{a:0}\t{b:0}\t{g:0.00}\n");
        return g;

        double Once(int n)
        {
            var run = prepare(n);
            var before = GC.GetAllocatedBytesForCurrentThread();
            run();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static readonly object Gate = new();

    private static double? ThreadCpu()
    {
        if (OperatingSystem.IsWindows()) return QueryThreadCycleTime(GetCurrentThread(), out var cycles) ? cycles : null;
        if (!OperatingSystem.IsLinux()) return null;
        try { return clock_gettime(3 /* CLOCK_THREAD_CPUTIME_ID */, out var t) == 0 ? t.Sec + t.Nsec / 1e9 : null; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);

    [System.Runtime.InteropServices.DllImport("libc")]
    private static extern int clock_gettime(int clock, out TimeSpec time);

    private struct TimeSpec
    {
        public long Sec;
        public long Nsec;
    }
}
