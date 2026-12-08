namespace Kept.Core.Planning;

/// <summary>The first half of priority: when it should happen. The 0–100 rank orders work within a horizon.</summary>
public enum Horizon
{
    Today = 0,
    ThisWeek = 1,
    WhenThereIsRoom = 2,
}

/// <summary>Deadline-bound work is placed first, before its target; flexible work moves, splits or shrinks around it.</summary>
public enum TimeClass
{
    Flexible = 0,
    DeadlineBound = 1,
}

public enum WorkStatus
{
    Open = 0,
    Done = 1,
    Dropped = 2,

    /// <summary>
    /// Waiting on someone else: off the plan until <see cref="WorkItem.WaitingUntil"/>, when it opens again. With no
    /// date it waits on its source (a ticket that is the customer's or the developers' move) until that says it's ours.
    /// </summary>
    Waiting = 3,
}
