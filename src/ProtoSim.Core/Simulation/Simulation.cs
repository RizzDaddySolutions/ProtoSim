using System.Diagnostics;
using System.Text.Json.Serialization;
using ProtoSim.Core.Data;
using ProtoSim.Core.Lookups;

namespace ProtoSim.Core.Simulation;

public enum SimulationKind
{
    /// <summary>The value holds still: it only changes when a client, the user, a scenario or logic writes it.</summary>
    None,
    Ramp,
    Sine,
    Triangle,
    Square,
    Random,
    RandomWalk,
    Counter,
    Toggle,
}

/// <summary>How a tag's value changes over time.</summary>
public sealed class SimulationSettings : ObservableObject
{
    private bool _enabled;
    private SimulationKind _kind = SimulationKind.Sine;
    private double _min;
    private double _max = 100;
    private double _periodSeconds = 10;
    private double _step = 1;
    private int _intervalMs = 500;

    public bool Enabled { get => _enabled; set => SetProperty(ref _enabled, value); }
    public SimulationKind Kind { get => _kind; set => SetProperty(ref _kind, value); }

    /// <summary>True when the value changes on its own (simulation on and a kind other than None).</summary>
    [JsonIgnore]
    public bool IsActive => Enabled && Kind != SimulationKind.None;

    /// <summary>Text has no numeric range to move through, so String tags can't be simulated.</summary>
    public static bool Supports(TagDataType type) => type != TagDataType.String;

    /// <summary>Min/Max bound the value (all kinds except None and Toggle).</summary>
    public static bool UsesRange(SimulationKind k) => k is not (SimulationKind.None or SimulationKind.Toggle);

    /// <summary>The update interval applies to every kind except None.</summary>
    public static bool UsesInterval(SimulationKind k) => k != SimulationKind.None;

    /// <summary>Period applies to the periodic wave shapes.</summary>
    public static bool UsesPeriod(SimulationKind k) =>
        k is SimulationKind.Ramp or SimulationKind.Sine or SimulationKind.Triangle or SimulationKind.Square;

    /// <summary>Step applies to incremental kinds.</summary>
    public static bool UsesStep(SimulationKind k) => k is SimulationKind.RandomWalk or SimulationKind.Counter;
    public double Min { get => _min; set => SetProperty(ref _min, value); }
    public double Max { get => _max; set => SetProperty(ref _max, value); }
    public double PeriodSeconds { get => _periodSeconds; set => SetProperty(ref _periodSeconds, value); }
    public double Step { get => _step; set => SetProperty(ref _step, value); }
    public int IntervalMs { get => _intervalMs; set => SetProperty(ref _intervalMs, value); }

    public SimulationSettings Clone() => new()
    {
        Enabled = Enabled,
        Kind = Kind,
        Min = Min,
        Max = Max,
        PeriodSeconds = PeriodSeconds,
        Step = Step,
        IntervalMs = IntervalMs,
    };

    /// <summary>Computes the next value. <paramref name="t"/> is seconds since the engine started.</summary>
    /// <param name="phaseOffset">
    /// Fraction of a period (0..1) added to the wave shapes, so tags with the same settings don't move in lockstep.
    /// </param>
    public double Evaluate(double t, double current, Random rng, double phaseOffset = 0)
    {
        double lo = Math.Min(Min, Max), hi = Math.Max(Min, Max);
        double span = hi - lo;
        double period = PeriodSeconds > 0.001 ? PeriodSeconds : 0.001;
        double cycles = t / period + phaseOffset;
        double phase = cycles - Math.Floor(cycles);

        return Kind switch
        {
            SimulationKind.Ramp => lo + span * phase,
            SimulationKind.Sine => lo + span / 2 + span / 2 * Math.Sin(2 * Math.PI * phase),
            SimulationKind.Triangle => lo + span * (phase < 0.5 ? 2 * phase : 2 - 2 * phase),
            SimulationKind.Square => phase < 0.5 ? lo : hi,
            SimulationKind.Random => lo + span * rng.NextDouble(),
            SimulationKind.RandomWalk => Math.Clamp(current + (rng.NextDouble() * 2 - 1) * Step, lo, hi),
            SimulationKind.Counter => current + Step > hi ? lo : Math.Max(current + Step, lo),
            SimulationKind.Toggle => current != 0 ? 0 : 1,
            _ => current,
        };
    }
}

/// <summary>A named, typed value mapped onto a device address, optionally driven by a simulation.</summary>
public sealed class SimTag : ObservableObject
{
    private string _name = "Tag";
    private string _address = string.Empty;
    private TagDataType _dataType = TagDataType.UInt16;
    private WordOrder _wordOrder = WordOrder.ABCD;
    private string _description = string.Empty;
    private SimulationSettings _simulation = new();
    private bool _writable;
    private volatile ITagBinding? _binding;

    public string Name
    {
        get => _name;
        set { if (SetProperty(ref _name, value)) ResetSeed(); }
    }

    public string Address
    {
        get => _address;
        set { if (SetProperty(ref _address, value?.Trim() ?? string.Empty)) ResetSeed(); }
    }
    public TagDataType DataType { get => _dataType; set { if (SetProperty(ref _dataType, value)) ClearUnsupportedSimulation(); } }
    public WordOrder WordOrder { get => _wordOrder; set => SetProperty(ref _wordOrder, value); }
    public string Description { get => _description; set => SetProperty(ref _description, value); }
    public SimulationSettings Simulation { get => _simulation; set { if (SetProperty(ref _simulation, value ?? new())) ClearUnsupportedSimulation(); } }

    /// <summary>False for String tags: they only hold the value that somebody writes.</summary>
    [JsonIgnore]
    public bool SupportsSimulation => SimulationSettings.Supports(DataType);

    /// <summary>True when the internal simulator drives this tag's value.</summary>
    [JsonIgnore]
    public bool IsSimulated => SupportsSimulation && Simulation.IsActive;

    /// <summary>Turns simulation off when the tag is a String, also for files saved while it was allowed.</summary>
    private void ClearUnsupportedSimulation()
    {
        if (SupportsSimulation) return;
        _simulation.Enabled = false;
        _simulation.Kind = SimulationKind.None;
    }

    private string? _clientId;
    private string? _clientTagId;
    private bool _sourceWritable;
    private string? _sourceError;
    public string? ClientId { get => _clientId; set { if (SetProperty(ref _clientId, value)) { SourceWritable = false; SourceError = null; UpdateWriteAccess(); } } }
    public string? ClientTagId { get => _clientTagId; set { if (SetProperty(ref _clientTagId, value)) { SourceWritable = false; SourceError = null; UpdateWriteAccess(); } } }
    [JsonIgnore]
    public bool IsClientBound => !string.IsNullOrEmpty(ClientId);
    [JsonIgnore]
    public bool SourceWritable { get => _sourceWritable; set { if (SetProperty(ref _sourceWritable, value)) UpdateWriteAccess(); } }
    [JsonIgnore]
    public string? SourceError { get => _sourceError; set => SetProperty(ref _sourceError, value); }
    [JsonIgnore]
    public bool CanEditValue => Lookup == null && (!IsClientBound || (SourceWritable && SourceError == null));

    /// <summary>Why the value can't be changed by hand; null when it can.</summary>
    [JsonIgnore]
    public string? ReadOnlyReason =>
        CanEditValue ? null : Lookup is { } l ? $"Set by the lookup table '{l.Table}'." : SourceError ?? "The source tag is read-only or unavailable.";

    private LookupValue? _lookup;

    /// <summary>The fixed value from a lookup table, or null. Nothing else may change the tag while it is set (see <see cref="LookupSet.Apply"/>).</summary>
    [JsonIgnore]
    public LookupValue? Lookup { get => _lookup; internal set { if (SetProperty(ref _lookup, value)) UpdateWriteAccess(); } }

    /// <summary>The table and number last found for the tag's name, so names aren't matched again and again.</summary>
    internal (LookupSet Set, string Name, (int Table, int? Number) Found)? LookupKey;
    private void UpdateWriteAccess()
    {
        if (_binding is { } binding) binding.RemoteWritable = _writable && Lookup == null && (!IsClientBound || SourceWritable);
        OnPropertyChanged(nameof(IsClientBound));
        OnPropertyChanged(nameof(CanEditValue));
    }

    /// <summary>Whether external clients may write this tag (where the protocol supports writes at all). Off by default.</summary>
    public bool Writable
    {
        get => _writable;
        set
        {
            bool changed = SetProperty(ref _writable, value);
            if (value)
            {
                _simulation.Kind = SimulationKind.None;
                        }
                        if (changed || value) UpdateWriteAccess();
                    }
                }

    /// <summary>Current binding to the device memory; null when the address is invalid.</summary>
    public ITagBinding? Binding
    {
        get => _binding;
        set
        {
            _binding = value;
            UpdateWriteAccess();
            OnPropertyChanged();
        }
    }

    internal double LastSimTime = double.NegativeInfinity;

    private int _seedSalt;
    private int? _seed;
    private Random? _rng;

    /// <summary>
    /// This tag's simulation seed. It comes from the tag's name and address (plus a salt the engine bumps when two
    /// tags would otherwise collide), so it is the same every time the project is loaded. It sets the tag's phase on
    /// the wave shapes, its random sequence, and where a Counter, Toggle or RandomWalk starts.
    /// </summary>
    [JsonIgnore]
    public int Seed => _seed ??= StableSeed(_name, _address, _seedSalt);

    /// <summary>The seed as a fraction in [0, 1).</summary>
    internal double SeedFraction => (uint)Seed / 4294967296.0;

    /// <summary>This tag's own random source for the Random and RandomWalk kinds. Only the engine thread uses it.</summary>
    internal Random Rng => _rng ??= new Random(Seed);

    /// <summary>Bumped by the engine when this tag's seed would match another tag's.</summary>
    [JsonIgnore]
    public int SeedSalt
    {
        get => _seedSalt;
        internal set { if (_seedSalt != value) { _seedSalt = value; ResetSeed(); } }
    }

    private void ResetSeed()
    {
        _seed = null;
        _rng = null;
    }

    /// <summary>FNV-1a over the text, then a final mix. Unlike string.GetHashCode it is stable across runs.</summary>
    public static int StableSeed(string name, string address, int salt)
    {
        uint h = 2166136261;
        void Mix(char c) { h ^= c; h *= 16777619; }
        foreach (char c in name) Mix(c);
        Mix('\u001F');
        foreach (char c in address) Mix(c);
        Mix('\u001F');
        h ^= (uint)salt;
        h *= 16777619;
        // murmur3 finalizer so near-identical names ("Tag1", "Tag2") land far apart.
        h ^= h >> 16; h *= 0x85EBCA6B; h ^= h >> 13; h *= 0xC2B2AE35; h ^= h >> 16;
        return unchecked((int)h);
    }

    private int _holds;

    /// <summary>
    /// True while something else drives this tag (a replay, a scenario or a logic program); its simulation pauses meanwhile.
    /// Several drivers can hold a tag at once; it is released when the last one lets go.
    /// </summary>
    public bool IsReplaying => Volatile.Read(ref _holds) > 0;

    /// <summary>Takes a hold on the tag (pauses its simulation). Pair every call with <see cref="Release"/>.</summary>
    public void Hold()
    {
        if (Interlocked.Increment(ref _holds) == 1) OnPropertyChanged(nameof(IsReplaying));
    }

    public void Release()
    {
        int n = Interlocked.Decrement(ref _holds);
        if (n < 0) Interlocked.Exchange(ref _holds, 0);
        if (n == 0) OnPropertyChanged(nameof(IsReplaying));
    }
}

/// <summary>Background engine that drives simulated tags at their configured intervals.</summary>
public sealed class SimulationEngine : IDisposable
{
    private readonly object _gate = new();
    private SimTag[] _tags = [];
    private CancellationTokenSource? _cts;
    private Task? _loop;

    /// <summary>When false, tags keep their current values.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Raised on the engine thread when a tag update throws.</summary>
    public event Action<SimTag, Exception>? TagFaulted;

    public void Add(SimTag tag)
    {
        lock (_gate)
        {
            // Two tags with the same name and address (e.g. on two copies of a device) would get the same seed and
            // move in lockstep; salt the newcomer until it is unique. Load order is stable, so the salt is too.
            var seeds = _tags.Select(t => t.Seed).ToHashSet();
            while (seeds.Contains(tag.Seed)) tag.SeedSalt++;
            _tags = [.. _tags, tag];
        }
    }

    public void Remove(SimTag tag)
    {
        lock (_gate) _tags = _tags.Where(t => !ReferenceEquals(t, tag)).ToArray();
    }

    public void Start()
    {
        if (_loop != null) return;
        _cts = new CancellationTokenSource();
        _loop = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
        var clock = Stopwatch.StartNew();
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsEnabled) continue;
                double t = clock.Elapsed.TotalSeconds;
                foreach (var tag in Volatile.Read(ref _tags))
                {
                    try { Step(tag, t); }
                    catch (Exception ex) { TagFaulted?.Invoke(tag, ex); }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Advances one tag. Public for testing.</summary>
    public static void Step(SimTag tag, double t)
    {
        var sim = tag.Simulation;
        var binding = tag.Binding;
        if (!tag.IsSimulated || binding == null || tag.IsReplaying || tag.IsClientBound) return;

        double interval = Math.Max(sim.IntervalMs, 10) / 1000.0;
        if (t - tag.LastSimTime < interval) return;
        bool first = double.IsNegativeInfinity(tag.LastSimTime);
        tag.LastSimTime = t;

        double current = ValueConverter.ToDouble(binding.Read());
        if (first) current = SeededStart(sim, current, tag.SeedFraction);
        double next = sim.Evaluate(t, current, tag.Rng, tag.SeedFraction);

        // For booleans, analog shapes become "above midpoint" so e.g. Square toggles nicely.
        if (binding.DataType == TagDataType.Bool && sim.Kind != SimulationKind.Toggle)
            next = next >= (sim.Min + sim.Max) / 2 ? 1 : 0;

        binding.Write(ValueConverter.FromDouble(next, binding.DataType));
    }

    /// <summary>
    /// Counter, Toggle and RandomWalk step from the current value, so tags that start equal stay equal (or bunched).
    /// On a tag's first step, start them from a point picked by the tag's seed instead.
    /// </summary>
    private static double SeededStart(SimulationSettings sim, double current, double seedFraction)
    {
        switch (sim.Kind)
        {
            case SimulationKind.Counter when sim.Step > 0:
            {
                double lo = Math.Min(sim.Min, sim.Max), hi = Math.Max(sim.Min, sim.Max);
                // Counter values are lo, lo + step, ...; pick one of them (Evaluate then advances it by one step).
                long slots = (long)Math.Floor((hi - lo) / sim.Step) + 1;
                return lo + Math.Floor(seedFraction * slots) * sim.Step - sim.Step;
            }
            case SimulationKind.Toggle:
                return seedFraction < 0.5 ? 0 : 1;
            case SimulationKind.RandomWalk:
            {
                // A walk that starts on (or outside) the range edge piles up against it alongside every other tag.
                // Keep a value somebody set inside the range; otherwise start from the seed's spot in the range.
                double lo = Math.Min(sim.Min, sim.Max), hi = Math.Max(sim.Min, sim.Max);
                return current > lo && current < hi ? current : lo + (hi - lo) * seedFraction;
            }
            default:
                return current;
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }
}
