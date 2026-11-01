namespace GLINT.Core.Assistant;

/// <summary>Single source of truth for what GLINT is doing; drives the orb and chat UI.</summary>
public enum AssistantState { Idle, Listening, Thinking, Responding, Executing, AwaitingApproval, Completed, Error }

public interface IAssistantActivity
{
    AssistantState State { get; }
    event EventHandler<AssistantState>? StateChanged;
    void Transition(AssistantState state);
}

public sealed class AssistantActivity : IAssistantActivity
{
    private int _state;
    public AssistantState State => (AssistantState)Volatile.Read(ref _state);
    public event EventHandler<AssistantState>? StateChanged;

    public void Transition(AssistantState state)
    {
        if (Interlocked.Exchange(ref _state, (int)state) != (int)state)
            StateChanged?.Invoke(this, state);
    }
}
