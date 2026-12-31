using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Channels;

namespace AETHER;

internal sealed partial class MediaWorker
{
    internal sealed record Work(Request Command, TaskCompletionSource<bool>? Reply, CancellationToken Token)
    {
        // Never fold a UI request across an acknowledged operation, retune or file write.
        internal string? Control => Reply != null ? null : Command switch
        {
            { Op: "set", Args: ["volume" or "mute", _] } => Command.Args[0],
            { Op: "set", Args: ["pause", "yes" or "no"] } or
            { Op: "command", Args: ["cycle", "pause"] } => "pause",
            { Op: "command", Args: ["seek", _, "absolute" or "relative", "exact"] } => "seek",
            _ => null
        };
    }

    // The channel signals readiness. Queue ownership changes only under the
    // short lock. No I/O, waits or continuations run under it.
    internal sealed class PlayerMailbox
    {
        readonly LinkedList<Work> queue = new();
        readonly Channel<bool> signal = Channel.CreateBounded<bool>(1);
        int ordinary;
        bool closed;
        internal Task<bool> WaitAsync(CancellationToken ct) => signal.Reader.WaitToReadAsync(ct).AsTask();

        internal bool Complete()
        {
            lock (queue)
            {
                if (closed) return false;
                closed = true;
                return signal.Writer.TryComplete();
            }
        }

        internal bool TryTake([NotNullWhen(true)] out Work? item)
        {
            lock (queue)
            {
                item = queue.First?.Value;
                if (item == null) return false;
                queue.RemoveFirst();
                if (item.Control == null) ordinary--;
                if (queue.Count == 0) signal.Reader.TryRead(out _);
                return true;
            }
        }

        static bool Combine(string[] prior, string[] next, out Request command)
        {
            command = null!;
            if (prior[2] != "relative" ||
                !double.TryParse(prior[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double a) ||
                !double.TryParse(next[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double b) ||
                !double.IsFinite(a + b) || Math.Sign(a) != Math.Sign(b)) return false;
            command = new("command", ["seek", (a + b).ToString(CultureInfo.InvariantCulture), "relative", "exact"]);
            return true;
        }

        internal bool TryWrite(Work item)
        {
            lock (queue)
            {
                if (closed) return false;
                if (item.Control is not { } kind)
                {
                    if (ordinary == 96) return false;
                    ordinary++;
                }
                else
                {
                    // Even with 96 ordinary entries there is space for the UI.
                    // Each gap has at most three states and 32 ordered seek runs.
                    int seeks = 0;
                    for (var node = queue.Last; node?.Value.Control is { } key;)
                    {
                        var old = node;
                        node = old.Previous;
                        if (key != kind) continue;
                        var prior = old.Value.Command;
                        if (key == "seek")
                        {
                            if (item.Command.Args[2] == "absolute") { queue.Remove(old); continue; }
                            // Direction reversals must stay ordered at file boundaries.
                            if (++seeks == 1 && Combine(prior.Args, item.Command.Args, out var sum))
                            {
                                item = item with { Command = sum };
                                queue.Remove(old);
                                break;
                            }
                            if (seeks >= 32) return false;
                            continue;
                        }
                        queue.Remove(old);
                        if (key == "pause" && item.Command.Op == "command")
                        {
                            if (prior.Op == "command")
                            {
                                if (queue.Count == 0) signal.Reader.TryRead(out _);
                                return true;
                            }
                            item = item with { Command = new("set", ["pause", prior.Args[1] == "yes" ? "no" : "yes"]) };
                        }
                        break;
                    }
                }
                queue.AddLast(item);
                if (queue.Count == 1) signal.Writer.TryWrite(true);
                return true;
            }
        }
    }
}
