using KSA;

namespace KSATelemetryOverlay.Telemetry;

/// Adds up the propellant that engines can burn. A tank is often shared by several engines, so each
/// store in it is counted only once.
internal sealed class PropellantTally
{
    private bool[] _counted = [];

    public float Mass { get; private set; }
    public float Capacity { get; private set; }
    public float Fraction => Capacity > 0f ? Math.Clamp(Mass / Capacity, 0f, 1f) : 0f;

    public void Begin(int storeCount)
    {
        if (_counted.Length < storeCount)
        {
            _counted = new bool[storeCount];
        }
        else
        {
            Array.Clear(_counted);
        }

        Mass = 0f;
        Capacity = 0f;
    }

    /// Counts what is in <paramref name="tanks"/> that an engine burning <paramref name="mix"/> can use.
    public void Add(in FlowOrder<Tank> tanks, ReactantMix mix, ReadOnlySpan<MoleState> stores)
    {
        ReadOnlySpan<Reactant> reactants = mix.Reactants;

        for (int level = 0; level < tanks.LevelCount; level++)
        {
            foreach (Tank? tank in tanks[level])
            {
                if (tank?.Moles is null)
                {
                    continue;
                }

                for (int r = 0; r < reactants.Length; r++)
                {
                    if (!tank.TryGetMole(reactants[r].Hash, out Mole mole))
                    {
                        continue;
                    }

                    int index = mole.StatesIdx;
                    if (index < 0 || index >= stores.Length || _counted[index])
                    {
                        continue;
                    }

                    _counted[index] = true;
                    float capacity = mole.GetStoredMass(mole.ContainerVolume);

                    if (capacity > 0f)
                    {
                        Mass += stores[index].Mass;
                        Capacity += capacity;
                    }
                }
            }
        }
    }
}
