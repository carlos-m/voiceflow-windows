using VoiceFlow.Core.Input;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class HotkeyGestureStateMachineTests
{
    private static HotkeyGestureStateMachine HoldOrDoubleTap() =>
        new(HotkeyMode.HoldOrDoubleTap, doubleTapWindowMs: 400, minimumHoldMs: 150);

    private static void AssertActions(IReadOnlyList<HotkeyGestureAction> actual, params HotkeyGestureAction[] expected) =>
        Assert.Equal(expected, actual);

    [Fact]
    public void Toggle_FirstPressStartsAndSecondPressStops()
    {
        var machine = new HotkeyGestureStateMachine(HotkeyMode.Toggle);

        AssertActions(machine.KeyDown(0), HotkeyGestureAction.Start);
        AssertActions(machine.KeyUp(80), HotkeyGestureAction.Ignore);
        AssertActions(machine.KeyDown(1000), HotkeyGestureAction.Stop);
        AssertActions(machine.KeyUp(1100), HotkeyGestureAction.Ignore);
        Assert.False(machine.IsSessionActive);
    }

    [Fact]
    public void Toggle_IgnoresAutoRepeat()
    {
        var machine = new HotkeyGestureStateMachine(HotkeyMode.Toggle);

        AssertActions(machine.KeyDown(0), HotkeyGestureAction.Start);
        AssertActions(machine.KeyDown(40), HotkeyGestureAction.Ignore);
        AssertActions(machine.KeyDown(80), HotkeyGestureAction.Ignore);
        AssertActions(machine.KeyUp(120), HotkeyGestureAction.Ignore);
        AssertActions(machine.KeyDown(200), HotkeyGestureAction.Stop);
    }

    [Fact]
    public void Hold_LongPressStopsOnRelease()
    {
        var machine = new HotkeyGestureStateMachine(HotkeyMode.Hold, minimumHoldMs: 150);

        AssertActions(machine.KeyDown(0), HotkeyGestureAction.Start);
        AssertActions(machine.KeyUp(250), HotkeyGestureAction.Stop);
        Assert.False(machine.IsSessionActive);
    }

    [Fact]
    public void Hold_ReleaseBeforeMinimumCancelsInsteadOfInserting()
    {
        var machine = new HotkeyGestureStateMachine(HotkeyMode.Hold, minimumHoldMs: 150);

        AssertActions(machine.KeyDown(0), HotkeyGestureAction.Start);
        AssertActions(machine.KeyUp(80), HotkeyGestureAction.Cancel);
        Assert.False(machine.IsSessionActive);
    }

    [Fact]
    public void Hold_MinimumBoundaryCountsAsAHold()
    {
        var machine = new HotkeyGestureStateMachine(HotkeyMode.Hold, minimumHoldMs: 150);

        machine.KeyDown(0);
        AssertActions(machine.KeyUp(150), HotkeyGestureAction.Stop);
    }

    [Fact]
    public void HoldOrDoubleTap_NormalHoldIsPushToTalk()
    {
        var machine = HoldOrDoubleTap();

        AssertActions(machine.KeyDown(0), HotkeyGestureAction.Start);
        AssertActions(machine.KeyDown(60), HotkeyGestureAction.Ignore); // auto-repeat
        AssertActions(machine.KeyUp(300), HotkeyGestureAction.Stop);
        Assert.False(machine.IsLocked);
        Assert.False(machine.IsWaitingForDoubleTap);
    }

    [Fact]
    public void HoldOrDoubleTap_DoubleTapInsideWindowLocksUntilTheNextPress()
    {
        var machine = HoldOrDoubleTap();

        AssertActions(machine.KeyDown(0), HotkeyGestureAction.Start);
        AssertActions(machine.KeyUp(90), HotkeyGestureAction.Ignore);
        Assert.True(machine.IsWaitingForDoubleTap);

        AssertActions(machine.KeyDown(300), HotkeyGestureAction.Lock);
        Assert.True(machine.IsLocked);
        Assert.False(machine.IsWaitingForDoubleTap);

        AssertActions(machine.KeyUp(500), HotkeyGestureAction.Ignore);
        Assert.True(machine.IsLocked);

        // The next press ends the hands-free session.
        AssertActions(machine.KeyDown(5000), HotkeyGestureAction.Stop);
        Assert.False(machine.IsLocked);
        Assert.False(machine.IsSessionActive);
        AssertActions(machine.KeyUp(5050), HotkeyGestureAction.Ignore);
    }

    [Fact]
    public void HoldOrDoubleTap_SecondPressAtTheWindowBoundaryStillLocks()
    {
        var machine = HoldOrDoubleTap();

        machine.KeyDown(0);
        machine.KeyUp(100);

        AssertActions(machine.KeyDown(500), HotkeyGestureAction.Lock);
    }

    [Fact]
    public void HoldOrDoubleTap_SecondPressOutsideWindowCancelsTheTapAndStartsFresh()
    {
        var machine = HoldOrDoubleTap();

        AssertActions(machine.KeyDown(0), HotkeyGestureAction.Start);
        AssertActions(machine.KeyUp(100), HotkeyGestureAction.Ignore);

        // 500 ms from the release is beyond the 400 ms window and no tick ran in between.
        AssertActions(
            machine.KeyDown(600),
            HotkeyGestureAction.Cancel,
            HotkeyGestureAction.Start);
        Assert.False(machine.IsWaitingForDoubleTap);
        Assert.True(machine.IsSessionActive);

        AssertActions(machine.KeyUp(900), HotkeyGestureAction.Stop);
    }

    [Fact]
    public void HoldOrDoubleTap_SingleQuickTapIsCancelledByTheWindowTick()
    {
        var machine = HoldOrDoubleTap();

        machine.KeyDown(0);
        AssertActions(machine.KeyUp(100), HotkeyGestureAction.Ignore);

        AssertActions(machine.Tick(400), HotkeyGestureAction.Ignore); // still inside the window
        AssertActions(machine.Tick(501), HotkeyGestureAction.Cancel);
        Assert.False(machine.IsSessionActive);
        Assert.False(machine.IsWaitingForDoubleTap);
    }

    [Fact]
    public void HoldOrDoubleTap_TickWithoutAPendingTapDoesNothing()
    {
        var machine = HoldOrDoubleTap();

        AssertActions(machine.Tick(5000), HotkeyGestureAction.Ignore);
    }

    [Fact]
    public void ModifiersThatDoNotMatchNeverStartASession()
    {
        var machine = new HotkeyGestureStateMachine(HotkeyMode.HoldOrDoubleTap);

        AssertActions(machine.KeyDown(0, modifiersMatch: false), HotkeyGestureAction.Ignore);
        AssertActions(machine.KeyUp(50), HotkeyGestureAction.Ignore);
        Assert.False(machine.IsSessionActive);

        AssertActions(machine.KeyDown(100, modifiersMatch: true), HotkeyGestureAction.Start);
        AssertActions(machine.KeyUp(400), HotkeyGestureAction.Stop);
    }

    [Fact]
    public void ReleasingModifiersBeforeTheBaseKeyStillStopsTheSession()
    {
        // KeyUp carries only the timestamp; the caller forwards it even when Ctrl/Alt are already
        // up, so push-to-talk finishes correctly.
        var machine = new HotkeyGestureStateMachine(HotkeyMode.Hold);

        machine.KeyDown(0);
        AssertActions(machine.KeyUp(220), HotkeyGestureAction.Stop);
    }

    [Fact]
    public void Reset_ForgetsAPendingDoubleTap()
    {
        var machine = HoldOrDoubleTap();
        machine.KeyDown(0);
        machine.KeyUp(100);
        Assert.True(machine.IsWaitingForDoubleTap);

        machine.Reset();

        Assert.False(machine.IsWaitingForDoubleTap);
        Assert.False(machine.IsSessionActive);
        AssertActions(machine.KeyDown(1000), HotkeyGestureAction.Start);
    }
}
