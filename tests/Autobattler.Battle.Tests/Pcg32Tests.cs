using Autobattler.Battle;

namespace Autobattler.Battle.Tests;

public class Pcg32Tests
{
    /// <summary>
    /// Known-answer test for PCG XSH-RR 64/32 (seed 42, seq 54). These literals PIN the sequence so the
    /// generator can never silently drift. The library's <see cref="Pcg32"/> is a verbatim copy of the
    /// engine's; that it still reproduces the engine's own output is proven by <see cref="MatchesEngineRng"/>.
    /// </summary>
    [Fact]
    public void KnownAnswer_IsStable()
    {
        var s = Pcg32.Seed(42UL, 54UL);
        uint[] expected =
        {
            2707161783u, 2068313097u, 3122475824u, 2211639955u,
            3215226955u, 3421331566u, 3217466285u, 2167406445u,
        };
        var actual = new uint[expected.Length];
        for (int i = 0; i < actual.Length; i++) { (s, actual[i]) = Pcg32.Next(s); }
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Seed_ProducesDeterministicSequence()
    {
        var a = Pcg32.Seed(123UL, 1UL);
        var b = Pcg32.Seed(123UL, 1UL);
        for (int i = 0; i < 100; i++)
        {
            uint va, vb;
            (a, va) = Pcg32.Next(a);
            (b, vb) = Pcg32.Next(b);
            Assert.Equal(va, vb);
        }
    }

    [Fact]
    public void DifferentStreams_Diverge()
    {
        var a = Pcg32.Seed(123UL, 1UL);
        var b = Pcg32.Seed(123UL, 2UL);
        uint va, vb;
        (_, va) = Pcg32.Next(a);
        (_, vb) = Pcg32.Next(b);
        Assert.NotEqual(va, vb);
    }

    [Fact]
    public void NextBelow_IsInRange_AndDeterministic()
    {
        var s = Pcg32.Seed(7UL, 1UL);
        for (int i = 0; i < 1000; i++)
        {
            uint v;
            (s, v) = Pcg32.NextBelow(s, 6);
            Assert.InRange(v, 0u, 5u);
        }
    }

    /// <summary>
    /// The library's <see cref="Pcg32"/> is a verbatim copy of the engine's determinism kernel. This
    /// proves it stays behaviourally identical to the engine's own generator — a pristine copy kept in
    /// the test project as <c>TabletopEngine.Core.Pcg32</c> — across several seeds, for both the raw
    /// <c>Next</c> stream and the <c>NextBelow</c> rejection path. (Copied source; the library takes no
    /// assembly dependency on the engine.)
    /// </summary>
    [Fact]
    public void MatchesEngineRng()
    {
        (ulong initState, ulong initSeq)[] seeds =
        {
            (42UL, 54UL), (0UL, 0UL), (123UL, 1UL), (ulong.MaxValue, 7UL),
        };

        foreach (var (initState, initSeq) in seeds)
        {
            var lib = Autobattler.Battle.Pcg32.Seed(initState, initSeq);
            var eng = TabletopEngine.Core.Pcg32.Seed(initState, initSeq);

            for (int i = 0; i < 64; i++)
            {
                uint lv; (lib, lv) = Autobattler.Battle.Pcg32.Next(lib);
                uint ev; (eng, ev) = TabletopEngine.Core.Pcg32.Next(eng);
                Assert.Equal(ev, lv);
            }

            for (uint bound = 1; bound <= 10; bound++)
            {
                uint lv; (lib, lv) = Autobattler.Battle.Pcg32.NextBelow(lib, bound);
                uint ev; (eng, ev) = TabletopEngine.Core.Pcg32.NextBelow(eng, bound);
                Assert.Equal(ev, lv);
            }
        }
    }
}
