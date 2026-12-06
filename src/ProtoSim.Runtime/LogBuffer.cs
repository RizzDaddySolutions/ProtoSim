using ProtoSim.Core.Diagnostics;

namespace ProtoSim.Runtime;

/// <summary>The latest traffic log entries of a device, client or link, numbered so a remote viewer can ask for what's new.</summary>
public sealed class LogBuffer(int capacity = 2000)
{
    private readonly object _gate = new();
    private readonly Queue<(long Seq, TrafficEntry Entry)> _entries = new();
    private readonly List<TrafficEntry> _drain = [];
    private long _seq;

    public long LastSeq { get { lock (_gate) return _seq; } }

    public void DrainFrom(TrafficLog log)
    {
        lock (_gate)
        {
            _drain.Clear();
            log.Drain(_drain, 10_000);
            foreach (var e in _drain)
            {
                _entries.Enqueue((++_seq, e));
                if (_entries.Count > capacity) _entries.Dequeue();
            }
        }
    }

    /// <summary>Entries numbered after <paramref name="afterSeq"/>, oldest first, at most <paramref name="max"/> (the newest ones).</summary>
    public IReadOnlyList<(long Seq, TrafficEntry Entry)> Since(long afterSeq, int max = 500)
    {
        lock (_gate)
        {
            var list = _entries.Where(e => e.Seq > afterSeq).ToList();
            return list.Count > max ? list.GetRange(list.Count - max, max) : list;
        }
    }
}
