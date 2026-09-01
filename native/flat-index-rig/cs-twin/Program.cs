// cs-twin: дзеркало flat-index-rig на C#. Ті самі файли, той самий протокол
// (repeats=30, медіана), та сама семантика запитів. Відповіді flat-варіанту
// йдуть у answers-файл для байт-в-байт звірки з Rust (run-rig.sh).

using System.Buffers.Binary;
using System.Diagnostics;

const uint MAGIC = 0x4752464C;
const int REPEATS = 30;
const uint NONE = uint.MaxValue;

if (args.Length < 1)
{
    Console.Error.WriteLine("usage: FlatIndexRig bench <genome> <queries> <answers-out> | selftest");
    return 2;
}
if (args[0] == "selftest") { return Selftest.Run(); }
return Bench(args[1], args[2], args[3]);

static int Bench(string genomePath, string queriesPath, string answersOut)
{
    var genome = File.ReadAllBytes(genomePath);
    var queries = File.ReadAllBytes(queriesPath);
    if (BinaryPrimitives.ReadUInt32LittleEndian(genome) != MAGIC) throw new InvalidDataException("genome magic");
    int slotsN = (int)BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(8));
    int days = (int)BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(12));
    int pairs = (int)BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(16));
    int teachers = (int)BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(20));
    int groups = (int)BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(24));

    var slots = new (uint teacher, uint g0, uint g1, ushort day, byte pair)[slotsN];
    for (int i = 0; i < slotsN; i++)
    {
        int o = 28 + i * 20;
        slots[i] = (
            BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(o)),
            BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(o + 8)),
            BinaryPrimitives.ReadUInt32LittleEndian(genome.AsSpan(o + 12)),
            BinaryPrimitives.ReadUInt16LittleEndian(genome.AsSpan(o + 16)),
            genome[o + 18]);
    }
    int qn = (int)BinaryPrimitives.ReadUInt32LittleEndian(queries.AsSpan(8));
    var qs = new (byte kind, uint teacher, uint g0, uint g1, ushort day, byte pair)[qn];
    for (int i = 0; i < qn; i++)
    {
        int o = 16 + i * 20;
        qs[i] = (
            queries[o],
            BinaryPrimitives.ReadUInt32LittleEndian(queries.AsSpan(o + 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(queries.AsSpan(o + 8)),
            BinaryPrimitives.ReadUInt32LittleEndian(queries.AsSpan(o + 12)),
            BinaryPrimitives.ReadUInt16LittleEndian(queries.AsSpan(o + 16)),
            queries[o + 18]);
    }
    int codesMax = days * pairs;
    int words = (codesMax + 63) / 64;

    // --- flat
    var buildMs = new List<double>(REPEATS);
    var queryNs = new List<double>(REPEATS);
    var answersFlat = new byte[qn];
    for (int rep = 0; rep < REPEATS; rep++)
    {
        var sw = Stopwatch.StartNew();
        var tBits = new ulong[teachers * words];
        var gBits = new ulong[groups * words];
        foreach (var s in slots)
        {
            int code = s.day * pairs + s.pair;
            tBits[s.teacher * words + code / 64] |= 1UL << (code % 64);
            if (s.g0 != NONE) gBits[s.g0 * words + code / 64] |= 1UL << (code % 64);
            if (s.g1 != NONE) gBits[s.g1 * words + code / 64] |= 1UL << (code % 64);
        }
        buildMs.Add(sw.Elapsed.TotalMilliseconds);

        sw.Restart();
        for (int i = 0; i < qn; i++)
        {
            var q = qs[i];
            int code = q.day * pairs + q.pair;
            bool free;
            switch (q.kind)
            {
                case 0:
                    free = (tBits[q.teacher * words + code / 64] >> (code % 64) & 1) == 0;
                    break;
                case 1:
                    free = (gBits[q.g0 * words + code / 64] >> (code % 64) & 1) == 0;
                    break;
                default:
                    bool t = (tBits[q.teacher * words + code / 64] >> (code % 64) & 1) == 0;
                    bool g0 = (gBits[q.g0 * words + code / 64] >> (code % 64) & 1) == 0;
                    bool g1 = q.g1 == NONE || (gBits[q.g1 * words + code / 64] >> (code % 64) & 1) == 0;
                    free = t && g0 && g1;
                    break;
            }
            answersFlat[i] = free ? (byte)1 : (byte)0;
        }
        queryNs.Add(sw.Elapsed.TotalNanoseconds / (double)qn);
    }

    // --- naive
    var nBuildMs = new List<double>(REPEATS);
    var nQueryNs = new List<double>(REPEATS);
    var answersNaive = new byte[qn];
    for (int rep = 0; rep < REPEATS; rep++)
    {
        var sw = Stopwatch.StartNew();
        var tIdx = new Dictionary<uint, HashSet<int>>();
        var gIdx = new Dictionary<uint, HashSet<int>>();
        foreach (var s in slots)
        {
            int code = s.day * pairs + s.pair;
            if (!tIdx.TryGetValue(s.teacher, out var ts)) tIdx[s.teacher] = ts = new HashSet<int>();
            ts.Add(code);
            if (s.g0 != NONE)
            {
                if (!gIdx.TryGetValue(s.g0, out var g0s)) gIdx[s.g0] = g0s = new HashSet<int>();
                g0s.Add(code);
            }
            if (s.g1 != NONE)
            {
                if (!gIdx.TryGetValue(s.g1, out var g1s)) gIdx[s.g1] = g1s = new HashSet<int>();
                g1s.Add(code);
            }
        }
        nBuildMs.Add(sw.Elapsed.TotalMilliseconds);

        sw.Restart();
        for (int i = 0; i < qn; i++)
        {
            var q = qs[i];
            int code = q.day * pairs + q.pair;
            bool t = q.kind == 1 || !(tIdx.TryGetValue(q.teacher, out var a) && a.Contains(code));
            bool g0 = q.kind == 0 || !(gIdx.TryGetValue(q.g0, out var b) && b.Contains(code));
            bool g1 = q.kind != 2 || q.g1 == NONE || !(gIdx.TryGetValue(q.g1, out var c) && c.Contains(code));
            answersNaive[i] = t && g0 && g1 ? (byte)1 : (byte)0;
        }
        nQueryNs.Add(sw.Elapsed.TotalNanoseconds / (double)qn);
    }

    if (!answersFlat.AsSpan().SequenceEqual(answersNaive))
    {
        Console.Error.WriteLine("SELF-CHECK FAILED: flat != naive answers");
        return 1;
    }
    File.WriteAllBytes(answersOut, answersFlat);

    Console.WriteLine(
        $"CS variant=flat build_ms={Med(buildMs):F2} ns_per_query={Med(queryNs):F1} | naive build_ms={Med(nBuildMs):F2} ns_per_query={Med(nQueryNs):F1} | queries={qn} selfcheck=OK");
    return 0;
}

static double Med(List<double> v)
{
    var a = v.ToArray();
    Array.Sort(a);
    return a[a.Length / 2];
}

static class Selftest
{
    public static int Run()
    {
        const uint NONE = uint.MaxValue;
        (uint, uint, uint, ushort, byte)[] slots =
        {
            (1, 10, NONE, 0, 0),
            (2, 10, 11, 0, 1),
            (1, 12, NONE, 3, 6),
        };
        var tOcc = new HashSet<uint>();
        var gOcc = new HashSet<uint>();
        foreach (var s in slots)
        {
            uint code = (uint)(s.Item4 * 7 + s.Item5);
            tOcc.Add(s.Item1 << 16 | code);
            if (s.Item2 != NONE) gOcc.Add(s.Item2 << 16 | code);
            if (s.Item3 != NONE) gOcc.Add(s.Item3 << 16 | code);
        }
        bool Check(uint entity, HashSet<uint> occ, ushort day, byte pair) => occ.Contains(entity << 16 | (uint)(day * 7 + pair));
        if (!Check(1, tOcc, 0, 0)) return 1;
        if (!Check(2, tOcc, 0, 1)) return 1;
        if (!Check(10, gOcc, 0, 0)) return 1;
        if (Check(199, tOcc, 59, 6)) return 1;
        Console.WriteLine("CS selftest=OK");
        return 0;
    }
}
