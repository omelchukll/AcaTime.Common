using System.Diagnostics;
using System.Text;

namespace AcaTime.Algorithm.Genetic.Diagnostics;

/// <summary>
/// Stage 3, Крок 0: лог-only діагностика басейнів (ILS-епізоди + пари витіснень
/// moved_class -&gt; evicted_class). Вмикається лише якщо задано BasinDiagFile;
/// без нього Enabled=false і кожен виклик — це один branch (нульовий вплив на пошук).
/// Формат: NDJSON, один рядок на подію.
/// </summary>
internal static class BasinDiag
{
    private static StreamWriter? _writer;
    private static bool _init;
    private static long _t0;

    internal static bool Enabled => _writer != null;

    internal static void Init(string? path)
    {
        if (_init)
            return;
        _init = true;
        if (string.IsNullOrWhiteSpace(path))
            return;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        _writer = new StreamWriter(path, append: false) { AutoFlush = true };
        _t0 = Stopwatch.GetTimestamp();
    }

    internal static long ElapsedMs =>
        _writer == null ? 0L : (Stopwatch.GetTimestamp() - _t0) * 1000L / Stopwatch.Frequency;

    private static void Emit(string json)
    {
        var w = _writer;
        if (w != null)
            w.WriteLine(json);
    }

    internal static void IlsStart(int ep, int best, int startScore)
    {
        if (!Enabled) return;
        Emit($"{{\"t\":\"ils_start\",\"ep\":{ep},\"best\":{best},\"start\":{startScore},\"ms\":{ElapsedMs}}}");
    }

    internal static void IlsEnd(int ep, int best, int endScore, int hamming)
    {
        if (!Enabled) return;
        Emit($"{{\"t\":\"ils_end\",\"ep\":{ep},\"best\":{best},\"end\":{endScore},\"hamming\":{hamming},\"ms\":{ElapsedMs}}}");
    }

    internal static void EvictPair(long movedClassId, long evictedClassId)
    {
        if (!Enabled) return;
        var sb = new StringBuilder(96);
        sb.Append("{\"t\":\"evict\",\"m\":").Append(movedClassId)
          .Append(",\"e\":").Append(evictedClassId)
          .Append(",\"ms\":").Append(ElapsedMs).Append('}');
        Emit(sb.ToString());
    }
}
