using KSATelemetryOverlay.Telemetry;
using Xunit;

namespace KSATelemetryOverlay.Tests;

public class MissionTests
{
    private static readonly Int128 Created = 50_000_000_000;
    private readonly MissionRegistry _missions = new();

    private Mission OnPad(string vehicle, double now) => Step(vehicle, now, launched: false, onGround: true, burning: false);

    private Mission Flying(string vehicle, double now) => Step(vehicle, now, launched: true, onGround: false, burning: true);

    private Mission Step(string vehicle, double now, bool launched, bool onGround, bool burning)
    {
        Mission mission = _missions.Resolve(Created, vehicle, now, launched, onGround);
        mission.Clock.Update(now, 50.0, launched, onGround, burning ? 5.0 : 0.0, burning);

        if (mission.Clock.LiftoffThisFrame)
        {
            _missions.RecordLiftoff(mission, new LaunchOrigin("Earth", 1, 2, 3));
        }

        return mission;
    }

    private void Launch(string vehicle, double at)
    {
        OnPad(vehicle, at - 1);
        Flying(vehicle, at);
        Flying(vehicle, at + 30);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the game's flag may already be set, for instance after settling on the pad
    public void WaitingOnThePadAfterARevertDoesNotStartTheClock(bool launchedFlag)
    {
        Launch("Falcon", 100);

        for (double t = 92; t <= 140; t++)
        {
            Mission mission = Step("Falcon", t, launchedFlag, onGround: true, burning: false);
            Assert.False(mission.Clock.HasLiftoff);
            Assert.Null(mission.Origin);
        }

        Assert.Equal(150, Flying("Falcon", 150).Clock.LiftoffUniverseSeconds);
    }

    [Fact]
    public void ReportsARevertOnce()
    {
        Launch("Falcon", 100);
        OnPad("Falcon", 92);
        Assert.True(_missions.RevertedThisFrame);
        OnPad("Falcon", 93);
        Assert.False(_missions.RevertedThisFrame);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // saved after landing
    public void PicksUpASavedFlight(bool onGround)
    {
        Launch("Falcon", 100);
        MissionRegistry reloaded = new();
        reloaded.ApplyEpochs(_missions.CaptureEpochs(), _missions.CaptureOrigins());

        Mission mission = reloaded.Resolve(Created, "Falcon", 500, hasLaunched: true, onGround);

        Assert.Equal(100, mission.Clock.LiftoffUniverseSeconds);
        Assert.Equal("Earth", mission.Origin?.Body);
    }

    [Fact]
    public void AnotherSaveWithTheSameCreationTimeStartsClean()
    {
        Launch("Falcon", 100);
        MissionRegistry otherSave = new();
        otherSave.ApplyEpochs(_missions.CaptureEpochs(), _missions.CaptureOrigins());

        Assert.False(otherSave.Resolve(Created, "Falcon", 500, hasLaunched: false, onGround: true).Clock.HasLiftoff);
    }

    [Fact]
    public void VehiclesCreatedTogetherHaveTheirOwnMissions()
    {
        Launch("Falcon", 100);
        Mission second = OnPad("Starship", 140);

        Assert.False(second.Clock.HasLiftoff);
        Flying("Starship", 200);
        Assert.Equal(200, OnPad("Starship", 201).Clock.LiftoffUniverseSeconds);
        Assert.Equal(100, Flying("Falcon", 202).Clock.LiftoffUniverseSeconds);
    }

    [Theory]
    [InlineData("Falcon_1")]
    [InlineData("Upper stage")]
    public void SeparatedStagesStayOnTheMission(string stage)
    {
        Launch("Falcon", 100);
        Mission booster = Flying("Falcon", 131);
        Assert.Same(booster, Flying(stage, 132));
        Assert.Same(booster, Step(stage, 200, launched: true, onGround: true, burning: false));
    }
}
