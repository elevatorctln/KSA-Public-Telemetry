using System.Runtime.CompilerServices;
using KSA;
using KSATelemetryOverlay.Telemetry;
using Xunit;

namespace KSATelemetryOverlay.Tests;

public class PropellantTests
{
    private static readonly Liquid _fuel = Substance(1);
    private static readonly Liquid _oxidizer = Substance(2);
    private static readonly Liquid _monopropellant = Substance(3);

    [Fact]
    public void RcsPropellantIsNotCounted()
    {
        // One tank holds both, so what counts is the propellant and not just the tank
        Tank tank = MakeTank((_fuel, 0), (_oxidizer, 1), (_monopropellant, 2));
        MoleState[] stores = [new() { Mass = 25f }, new() { Mass = 25f }, new() { Mass = 100f }];
        PropellantTally tally = new();

        tally.Begin(stores.Length);
        tally.Add(Order(tank), Mix(_fuel, _oxidizer), stores);

        Assert.Equal(200f, tally.Capacity);
        Assert.Equal(0.25f, tally.Fraction);
    }

    [Fact]
    public void SharedTankIsCountedOnceAndEachSampleStartsOver()
    {
        Tank shared = MakeTank((_fuel, 0));
        Tank second = MakeTank((_fuel, 1));
        MoleState[] stores = [new() { Mass = 100f }, new() { Mass = 0f }];
        PropellantTally tally = new();

        for (int sample = 0; sample < 2; sample++)
        {
            tally.Begin(stores.Length);
            tally.Add(Order(shared), Mix(_fuel), stores);
            tally.Add(Order(shared, second), Mix(_fuel), stores);

            Assert.Equal(200f, tally.Capacity);
            Assert.Equal(0.5f, tally.Fraction);
        }
    }

    [Fact]
    public void NoEnginesReadsEmpty()
    {
        PropellantTally tally = new();
        tally.Begin(3);
        Assert.Equal(0f, tally.Fraction);
    }

    private static FlowOrder<Tank> Order(params Tank[] tanks)
        => new(tanks, [0, tanks.Length], [tanks.Length], reversed: true, sameStageOnly: true);

    private static ReactantMix Mix(params Liquid[] liquids)
        => new([.. liquids.Select(l => new Reactant { Hash = l.Hash, MassFraction = 1f / liquids.Length, SubstancePhase = l })], "test");

    // The game's constructors need its asset library, so these are made without running them.
    private static T Blank<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static Liquid Substance(uint id)
    {
        Liquid liquid = Blank<Liquid>();
        liquid.StorageDensity = 100f;
        liquid.Hash = new KeyHash(id);
        return liquid;
    }

    private static Tank MakeTank(params (Liquid Liquid, int Index)[] contents)
    {
        Tank tank = Blank<Tank>();
        tank.Moles = [];

        foreach ((Liquid liquid, int index) in contents)
        {
            Mole mole = Blank<Mole>();
            mole.SubstancePhase = liquid;
            mole.ContainerVolume = 1f;
            mole.StatesIdx = index;
            tank.Moles.Add(mole);
        }

        return tank;
    }
}
