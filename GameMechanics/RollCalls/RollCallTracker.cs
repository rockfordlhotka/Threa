using System;
using System.Collections.Generic;
using System.Linq;

namespace GameMechanics.RollCalls;

/// <summary>
/// The open and recently closed calls for a roll, per table, in memory (design/CALLED_ROLLS.md, "The call"); a
/// singleton. <see cref="RollCallService"/> holds the rules; this keeps the state and makes each answer happen once:
/// an answer is begun (<see cref="TryBeginAnswer"/>), then finished or abandoned, and a second answer for the same
/// character meanwhile is refused. An app restart loses every call.
/// </summary>
public class RollCallTracker
{
    /// <summary>A call changed (made, answered, closed, cancelled or dismissed): table id, call id.</summary>
    public event Action<Guid, Guid>? Changed;

    /// <summary>How long a closed call stays in the GM's list when nobody dismisses it.</summary>
    public TimeSpan Retention { get; set; } = TimeSpan.FromHours(12);

    private readonly object _lock = new();
    private readonly Dictionary<Guid, RollCall> _calls = [];
    // Answers being rolled now (call id, character id)
    private readonly HashSet<(Guid, int)> _answering = [];

    /// <summary>Adds a new call (closed at once when nobody in it can roll).</summary>
    public RollCall Add(RollCall call)
    {
        lock (_lock)
        {
            Purge();
            call = CloseIfDone(call);
            _calls[call.CallId] = call;
        }
        Raise(call);
        return call;
    }

    /// <summary>A call by id, or null.</summary>
    public RollCall? Get(Guid callId)
    {
        lock (_lock)
            return _calls.GetValueOrDefault(callId);
    }

    /// <summary>A table's calls (open, and closed ones not yet dismissed), oldest first.</summary>
    public IReadOnlyList<RollCall> ForTable(Guid tableId)
    {
        lock (_lock)
        {
            Purge();
            return _calls.Values.Where(c => c.TableId == tableId).OrderBy(c => c.CalledAt).ToList();
        }
    }

    /// <summary>The open calls still waiting for <paramref name="characterId"/>'s roll, oldest first.</summary>
    public IReadOnlyList<RollCall> WaitingFor(int characterId)
    {
        lock (_lock)
            return _calls.Values.Where(c => c.IsWaitingFor(characterId)).OrderBy(c => c.CalledAt).ToList();
    }

    /// <summary>
    /// Starts <paramref name="characterId"/>'s answer to a call: null when it may go ahead (then call
    /// <see cref="Finish"/> or <see cref="Abandon"/>), else why not.
    /// </summary>
    public string? TryBeginAnswer(Guid callId, int characterId)
    {
        lock (_lock)
        {
            if (!_calls.TryGetValue(callId, out var call))
                return "That call for a roll is no longer open.";
            var answer = call.AnswerFor(characterId);
            if (answer == null)
                return "That character wasn't called to roll.";
            if (_answering.Contains((callId, characterId)))
                return $"{answer.CharacterName}'s roll is already being made.";
            if (answer.Status != RollCallAnswerStatus.Waiting)
                return answer.Status == RollCallAnswerStatus.Rolled
                    ? $"{answer.CharacterName} has already rolled."
                    : $"{answer.CharacterName} isn't waiting to roll.";
            if (call.IsClosed)
                return "That call for a roll is closed.";
            _answering.Add((callId, characterId));
            return null;
        }
    }

    /// <summary>
    /// Ends an answer begun with <see cref="TryBeginAnswer"/>: the character's place becomes
    /// <paramref name="answer"/> (rolled, or skipped). It lands even when the GM closed or cancelled the call meanwhile:
    /// a roll that happened stands. Returns the call, or null when it is gone.
    /// </summary>
    public RollCall? Finish(Guid callId, RollCallAnswer answer)
    {
        RollCall? updated;
        lock (_lock)
        {
            _answering.Remove((callId, answer.CharacterId));
            if (!_calls.TryGetValue(callId, out var call))
                return null;
            updated = CloseIfDone(Replace(call, answer));
            _calls[callId] = updated;
        }
        Raise(updated);
        return updated;
    }

    /// <summary>Gives up an answer begun with <see cref="TryBeginAnswer"/> (it failed): the character still waits.</summary>
    public void Abandon(Guid callId, int characterId)
    {
        RollCall? call;
        lock (_lock)
        {
            _answering.Remove((callId, characterId));
            if (!_calls.TryGetValue(callId, out call))
                return;
            // Closed or cancelled while this answer was being made: nobody else will finish it
            if (call.IsClosed && call.AnswerFor(characterId) is { Status: RollCallAnswerStatus.Waiting } waiting)
            {
                call = Replace(call, waiting with
                {
                    Status = call.IsCancelled ? RollCallAnswerStatus.Cancelled : RollCallAnswerStatus.NoAnswer
                });
                _calls[callId] = call;
            }
        }
        Raise(call);
    }

    /// <summary>
    /// Takes a waiting character out of an open call (dead or passed out since it was made). Null when they weren't
    /// waiting, or their answer is being made.
    /// </summary>
    public RollCall? Skip(Guid callId, int characterId, string reason)
    {
        RollCall? updated;
        lock (_lock)
        {
            if (!_calls.TryGetValue(callId, out var call) || call.IsClosed
                || _answering.Contains((callId, characterId))
                || call.AnswerFor(characterId) is not { Status: RollCallAnswerStatus.Waiting } answer)
                return null;
            updated = CloseIfDone(Replace(call, answer with { Status = RollCallAnswerStatus.Skipped, Reason = reason }));
            _calls[callId] = updated;
        }
        Raise(updated);
        return updated;
    }

    /// <summary>Closes a call: whoever hasn't answered gets no answer (an answer being made still lands).</summary>
    public RollCall? Close(Guid callId) => End(callId, cancelled: false);

    /// <summary>Cancels a call: whoever hasn't answered is let off (rolls already made stand).</summary>
    public RollCall? Cancel(Guid callId) => End(callId, cancelled: true);

    /// <summary>
    /// Takes a closed call off the GM's list: null when done (or already gone), else why not (it is still open, or an
    /// answer to it is still being rolled, whose roll would land nowhere).
    /// </summary>
    public string? Dismiss(Guid callId)
    {
        RollCall? call;
        lock (_lock)
        {
            if (!_calls.TryGetValue(callId, out call))
                return null;
            if (!call.IsClosed)
                return "Close the call first.";
            if (_answering.Any(a => a.Item1 == callId))
                return "A roll for that call is still being made; try again in a moment.";
            _calls.Remove(callId);
        }
        Raise(call);
        return null;
    }

    /// <summary>
    /// Brings the call's "hidden from players" marks up to date (the GM hid or revealed an NPC since): character id →
    /// hidden. Characters not given keep theirs. Returns the call, or null when it is gone.
    /// </summary>
    public RollCall? SetHidden(Guid callId, IReadOnlyDictionary<int, bool> hidden)
    {
        RollCall? updated;
        lock (_lock)
        {
            if (!_calls.TryGetValue(callId, out var call))
                return null;
            if (!call.Answers.Any(a => hidden.TryGetValue(a.CharacterId, out bool h) && h != a.HiddenFromPlayers))
                return call;
            updated = call with
            {
                Answers = call.Answers
                    .Select(a => hidden.TryGetValue(a.CharacterId, out bool h) ? a with { HiddenFromPlayers = h } : a)
                    .ToList()
            };
            _calls[callId] = updated;
        }
        Raise(updated);
        return updated;
    }

    private RollCall? End(Guid callId, bool cancelled)
    {
        RollCall? updated;
        lock (_lock)
        {
            if (!_calls.TryGetValue(callId, out var call) || call.IsClosed)
                return null;
            var status = cancelled ? RollCallAnswerStatus.Cancelled : RollCallAnswerStatus.NoAnswer;
            updated = call with
            {
                IsClosed = true,
                IsCancelled = cancelled,
                ClosedAt = DateTime.UtcNow,
                Answers = call.Answers
                    .Select(a => a.Status == RollCallAnswerStatus.Waiting && !_answering.Contains((callId, a.CharacterId))
                        ? a with { Status = status }
                        : a)
                    .ToList()
            };
            _calls[callId] = updated;
        }
        Raise(updated);
        return updated;
    }

    private static RollCall Replace(RollCall call, RollCallAnswer answer) => call with
    {
        Answers = call.Answers.Select(a => a.CharacterId == answer.CharacterId ? answer : a).ToList()
    };

    // A call nobody is still waiting on closes by itself
    private RollCall CloseIfDone(RollCall call) =>
        !call.IsClosed && call.Answers.All(a => a.Status != RollCallAnswerStatus.Waiting)
            ? call with { IsClosed = true, ClosedAt = DateTime.UtcNow }
            : call;

    private void Purge()
    {
        var cutoff = DateTime.UtcNow - Retention;
        foreach (var id in _calls.Values.Where(c => c.IsClosed && c.ClosedAt < cutoff).Select(c => c.CallId).ToList())
            _calls.Remove(id);
    }

    // Each subscriber on its own: one that throws (a page gone) mustn't undo a change already made, such as a roll
    // whose boost is paid, nor keep the others from hearing of it
    private void Raise(RollCall? call)
    {
        if (call == null || Changed is not { } handlers)
            return;
        foreach (var handler in handlers.GetInvocationList().Cast<Action<Guid, Guid>>())
        {
            try
            {
                handler(call.TableId, call.CallId);
            }
            catch
            {
                // A subscriber's failure is its own
            }
        }
    }
}
