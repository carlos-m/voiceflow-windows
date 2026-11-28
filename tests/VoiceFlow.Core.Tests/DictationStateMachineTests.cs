using VoiceFlow.Core.Pipeline;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class DictationStateMachineTests
{
    [Fact]
    public void HappyPath_TransitionsAreAllowed()
    {
        var machine = new DictationStateMachine();
        machine.TransitionTo(DictationState.Initializing);
        machine.TransitionTo(DictationState.Listening);
        machine.TransitionTo(DictationState.Processing);
        machine.TransitionTo(DictationState.Inserting);
        machine.TransitionTo(DictationState.Completed);
        machine.TransitionTo(DictationState.Ready);
        Assert.Equal(DictationState.Ready, machine.State);
    }

    [Theory]
    [InlineData(DictationState.Ready, DictationState.Listening)]
    [InlineData(DictationState.Ready, DictationState.Error)]
    [InlineData(DictationState.Listening, DictationState.Inserting)]
    [InlineData(DictationState.Processing, DictationState.Listening)]
    [InlineData(DictationState.Inserting, DictationState.Processing)]
    [InlineData(DictationState.Completed, DictationState.Listening)]
    public void InvalidTransitions_AreRejected(DictationState from, DictationState to)
    {
        var machine = MoveTo(from);
        Assert.False(machine.CanTransitionTo(to));
        Assert.False(machine.TryTransitionTo(to));
        Assert.Throws<InvalidStateTransitionException>(() => machine.TransitionTo(to));
        Assert.Equal(from, machine.State);
    }

    [Theory]
    [InlineData(DictationState.Initializing, DictationState.Error)]
    [InlineData(DictationState.Listening, DictationState.Error)]
    [InlineData(DictationState.Listening, DictationState.Ready)]
    [InlineData(DictationState.Processing, DictationState.Error)]
    [InlineData(DictationState.Inserting, DictationState.Error)]
    [InlineData(DictationState.Completed, DictationState.Initializing)]
    [InlineData(DictationState.Error, DictationState.Initializing)]
    [InlineData(DictationState.Error, DictationState.Ready)]
    public void RecoveryTransitions_AreAllowed(DictationState from, DictationState to)
    {
        var machine = MoveTo(from);
        Assert.True(machine.TryTransitionTo(to));
        Assert.Equal(to, machine.State);
    }

    [Fact]
    public void ChangedEvent_ReportsNewState()
    {
        var machine = new DictationStateMachine();
        DictationState? observed = null;
        machine.Changed += (_, e) => observed = e.State;
        machine.TransitionTo(DictationState.Initializing, "Starting");
        Assert.Equal(DictationState.Initializing, observed);
    }

    private static DictationStateMachine MoveTo(DictationState state)
    {
        var machine = new DictationStateMachine();
        if (state == DictationState.Ready)
        {
            return machine;
        }

        machine.TransitionTo(DictationState.Initializing);
        if (state == DictationState.Initializing)
        {
            return machine;
        }

        machine.TransitionTo(DictationState.Listening);
        if (state == DictationState.Listening)
        {
            return machine;
        }

        machine.TransitionTo(DictationState.Processing);
        if (state == DictationState.Processing)
        {
            return machine;
        }

        if (state == DictationState.Error)
        {
            machine.TransitionTo(DictationState.Error);
            return machine;
        }

        machine.TransitionTo(DictationState.Inserting);
        if (state == DictationState.Inserting)
        {
            return machine;
        }

        machine.TransitionTo(DictationState.Completed);
        return machine;
    }
}
