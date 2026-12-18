using System.Collections.Concurrent;
using System.Diagnostics;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;

namespace ProtoSim.Protocols.OpcUa;

/// <summary>OPC UA client session: browse, read, write and subscribe.</summary>
public sealed class OpcUaClient(OpcUaClientSettings settings, ClientContext context) : IProtocolClient, IProtocolTagBrowser
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, (DataValue Value, long Updates)> _subscriptionValues = new();
    private ApplicationConfiguration? _config;
    private Session? _session;
    private Subscription? _subscription;
    private string _subscriptionKey = string.Empty;

    public bool IsConnected => _session?.Connected == true;

    private ITrafficLog Log => context.Log;
    private string Remote => settings.EndpointUrl;

    // The OPC UA stack does blocking work (certificates, sockets) and must not run on a UI thread.
    public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.Run(() => ConnectCoreAsync(cancellationToken), cancellationToken);

    private async Task ConnectCoreAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try { await EnsureSessionAsync(cancellationToken); }
        finally { _gate.Release(); }
    }

    public Task DisconnectAsync() => Task.Run(DisconnectCoreAsync);

    private async Task DisconnectCoreAsync()
    {
        await _gate.WaitAsync();
        try { await CloseCoreAsync(); }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _gate.Dispose();
    }

    public static string Endpoint(OpcUaServerSettings s) => OpcUaServer.BuildEndpointUrl(s);

    private async Task CloseCoreAsync()
    {
        var session = _session;
        _session = null;
        _subscription = null;
        _subscriptionKey = string.Empty;
        _subscriptionValues.Clear();
        if (session == null) return;
        try { await session.CloseAsync(CancellationToken.None); }
        catch (Exception) { /* closing anyway */ }
        session.Dispose();
        Log.Info(Remote, "Disconnected");
    }

    private async Task<Session> EnsureSessionAsync(CancellationToken ct)
    {
        if (_session is { Connected: true } existing) return existing;
        if (_session != null) await CloseCoreAsync();

        _config ??= await CreateConfigurationAsync(ct);
        Log.Info(Remote, $"Connecting ({(settings.UseSecurity ? "most secure endpoint" : "security None")})…");

        bool requireSecureChannel = settings.UseSecurity || !string.IsNullOrEmpty(settings.UserName);
        var endpointDescription = await CoreClientUtils.SelectEndpointAsync(_config, settings.EndpointUrl, requireSecureChannel, OpcUaConfiguration.Telemetry, ct)
            ?? throw new InvalidOperationException($"{settings.EndpointUrl} offers no usable endpoint.");
        var endpoint = new ConfiguredEndpoint(null, endpointDescription, EndpointConfiguration.Create(_config));
        IUserIdentity identity = string.IsNullOrEmpty(settings.UserName)
            ? new UserIdentity(new AnonymousIdentityToken())
            : new UserIdentity(settings.UserName, System.Text.Encoding.UTF8.GetBytes(settings.Password ?? string.Empty));

        var factory = new DefaultSessionFactory(OpcUaConfiguration.Telemetry);
        var session = (Session)await factory.CreateAsync(_config, endpoint, false, "ProtoSim client",
            (uint)settings.SessionTimeoutMs, identity, Array.Empty<string>(), ct);
        session.OperationTimeout = settings.OperationTimeoutMs;
        _session = session;

        using var policies = new SecurityPolicies();
        var securityPolicyUri = endpointDescription.SecurityPolicyUri;
        var sec = endpointDescription.SecurityMode == MessageSecurityMode.None
            ? "None"
            : $"{endpointDescription.SecurityMode} {(securityPolicyUri is { Length: > 0 }
                ? policies.GetDisplayName(securityPolicyUri) ?? securityPolicyUri
                : "Unknown")}";
        Log.Info(Remote, $"Session created · security {sec} · {(string.IsNullOrEmpty(settings.UserName) ? "anonymous" : $"user {settings.UserName}")}");
        return session;
    }

    private async Task<ApplicationConfiguration> CreateConfigurationAsync(CancellationToken ct)
    {
        var config = await OpcUaConfiguration.CreateAsync("ProtoSim OPC UA Client", ApplicationType.Client,
            settings.AutoAcceptServerCertificate,
            c => c.ClientConfiguration = new ClientConfiguration { DefaultSessionTimeout = settings.SessionTimeoutMs },
            ct);
        var app = new ApplicationInstance(config, OpcUaConfiguration.Telemetry)
        {
            ApplicationName = config.ApplicationName,
            ApplicationType = ApplicationType.Client,
        };
        await app.CheckApplicationInstanceCertificatesAsync(false, null, ct);
        return config;
    }

    public Task<ClientResult> ExecuteAsync(object request, CancellationToken cancellationToken = default) =>
        Task.Run(() => ExecuteCoreAsync(request, cancellationToken), cancellationToken);

    private async Task<ClientResult> ExecuteCoreAsync(object request, CancellationToken cancellationToken)
    {
        var r = (OpcUaClientRequest)request;
        var sw = Stopwatch.StartNew();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var session = await EnsureSessionAsync(cancellationToken);
            var rows = r.Operation switch
            {
                OpcUaOperation.Read => await ReadAsync(session, ParseNodeIds(r.NodeIds, required: true), cancellationToken),
                OpcUaOperation.Write => await WriteAsync(session, r, cancellationToken),
                OpcUaOperation.Browse => await BrowseAsync(session, r, cancellationToken),
                OpcUaOperation.Subscribe => await SubscribeAsync(session, r, cancellationToken),
                _ => throw new NotSupportedException(r.Operation.ToString()),
            };
            return ClientResult.Ok($"{r.Operation}: OK ({rows.Count} rows)", rows, sw.Elapsed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ServiceResultException ex)
        {
            Log.Error(Remote, $"{r.Operation} failed: {DescribeStatus(ex.StatusCode)} {ex.Message}");
            if (ex.StatusCode == StatusCodes.BadSessionIdInvalid || ex.StatusCode == StatusCodes.BadSessionClosed ||
                ex.StatusCode == StatusCodes.BadConnectionClosed || ex.StatusCode == StatusCodes.BadNotConnected)
                await CloseCoreAsync();
            return ClientResult.Fail($"{DescribeStatus(ex.StatusCode)}: {ex.Message}", sw.Elapsed);
        }
        catch (Exception ex)
        {
            Log.Error(Remote, $"{r.Operation} failed: {ex.Message}");
            return ClientResult.Fail(ex.Message, sw.Elapsed);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static List<NodeId> ParseNodeIds(string text, bool required)
    {
        var ids = (text ?? string.Empty)
            .Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s =>
            {
                try { return NodeId.Parse(s); }
                catch (Exception) { throw new FormatException($"'{s}' is not a valid node ID (e.g. ns=2;s=Plant/Tank1/Level or i=2258)."); }
            })
            .ToList();
        if (required && ids.Count == 0) throw new FormatException("Enter at least one node ID.");
        return ids;
    }

    private static string FormatValue(DataValue dv)
    {
        var v = dv.WrappedValue.AsBoxedObject();
        return v switch
        {
            null => "(null)",
            Array a => "[" + string.Join(", ", a.Cast<object?>().Take(20).Select(x => ValueConverter.Format(x))) + (a.Length > 20 ? ", …" : "") + "]",
            LocalizedText lt => lt.Text ?? string.Empty,
            _ => ValueConverter.Format(v),
        };
    }

    private static string DescribeStatus(StatusCode status) => status.ToString();

    /// <summary>The value as a plain CLR scalar for tag mapping; null for arrays and structures.</summary>
    private static object? Scalar(DataValue dv) => dv.WrappedValue.AsBoxedObject() switch
    {
        null or Array => null,
        LocalizedText lt => lt.Text ?? string.Empty,
        bool or sbyte or byte or short or ushort or int or uint or long or ulong or float or double or string => dv.WrappedValue.AsBoxedObject(),
        DateTime d => d.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        var other => other.ToString(),
    };

    private static string Describe(DataValue dv) =>
        $"{DescribeStatus(dv.StatusCode)} · {dv.WrappedValue.TypeInfo.BuiltInType} · {dv.SourceTimestamp.ToLocalTime():HH:mm:ss.fff}";

    private async Task<IReadOnlyList<ClientResultRow>> ReadAsync(Session session, List<NodeId> ids, CancellationToken ct)
    {
        var values = await ReadValuesAsync(session, ids, ct);
        return ids.Select((id, i) => new ClientResultRow(id.ToString(), Describe(values[i]), FormatValue(values[i]))
        {
            Typed = Scalar(values[i]),
            Error = StatusCode.IsGood(values[i].StatusCode) ? null : DescribeStatus(values[i].StatusCode),
        }).ToList();
    }

    private async Task<IList<DataValue>> ReadValuesAsync(Session session, IList<NodeId> ids, CancellationToken ct)
    {
        var toRead = ids.Select(id => new ReadValueId { NodeId = id, AttributeId = Attributes.Value }).ToArray();
        Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Tx, Remote, $"Read {ids.Count} node(s)"));
        var response = await session.ReadAsync(null, 0, TimestampsToReturn.Both, toRead, ct);
        var results = response.Results.ToArray()
            ?? throw new InvalidOperationException("Read response did not contain results.");
        ClientBase.ValidateResponse<ReadValueId, DataValue>(
            (IReadOnlyList<DataValue>)results,
            (IReadOnlyList<ReadValueId>)toRead);
        int good = results.Count(v => StatusCode.IsGood(v.StatusCode));
        Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Rx, Remote, $"Read → {good}/{ids.Count} Good"));
        return results;
    }

    private async Task<IReadOnlyList<ClientResultRow>> WriteAsync(Session session, OpcUaClientRequest r, CancellationToken ct)
    {
        var ids = ParseNodeIds(r.NodeIds, required: true);
        var texts = (r.Values ?? string.Empty).Split('|');
        if (texts.Length != 1 && texts.Length != ids.Count)
            throw new FormatException($"Enter one value, or {ids.Count} values separated by '|'.");

        // Read first so each value is converted to the node's actual data type.
        var current = await ReadValuesAsync(session, ids, ct);
        var writes = new List<WriteValue>();
        for (int i = 0; i < ids.Count; i++)
        {
            var text = texts.Length == 1 ? texts[0] : texts[i];
            var builtIn = current[i].WrappedValue.TypeInfo.BuiltInType;
            var tagType = TagType(builtIn)
                ?? throw new FormatException($"{ids[i]} has type {builtIn}, which this client cannot write.");
            object value = ValueConverter.Parse(text, tagType);
            value = builtIn switch
            {
                BuiltInType.SByte => Convert.ToSByte(value),
                BuiltInType.Byte => Convert.ToByte(value),
                _ => value,
            };
            Variant variant = builtIn switch
            {
                BuiltInType.Boolean => Variant.From((bool)value),
                BuiltInType.SByte => Variant.From((sbyte)value),
                BuiltInType.Byte => Variant.From((byte)value),
                BuiltInType.Int16 => Variant.From((short)value),
                BuiltInType.UInt16 => Variant.From((ushort)value),
                BuiltInType.Int32 => Variant.From((int)value),
                BuiltInType.UInt32 => Variant.From((uint)value),
                BuiltInType.Int64 => Variant.From((long)value),
                BuiltInType.UInt64 => Variant.From((ulong)value),
                BuiltInType.Float => Variant.From((float)value),
                BuiltInType.Double => Variant.From((double)value),
                BuiltInType.String => Variant.From((string)value),
                _ => throw new InvalidOperationException($"Unsupported built-in type: {builtIn}"),
            };
            writes.Add(new WriteValue { NodeId = ids[i], AttributeId = Attributes.Value, Value = new DataValue(variant) });
        }

        Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Tx, Remote, $"Write {writes.Count} node(s)"));
        var response = await session.WriteAsync(null, writes.ToArray(), ct);
        var writeResults = response.Results.ToArray()
            ?? throw new InvalidOperationException("Write response did not contain results.");
        ClientBase.ValidateResponse<WriteValue, StatusCode>(
            (IReadOnlyList<StatusCode>)writeResults, (IReadOnlyList<WriteValue>)writes.ToArray());
        Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Rx, Remote,
            $"Write → {string.Join(", ", writeResults.Select(s => DescribeStatus(s)))}"));

        var bad = writeResults.FirstOrDefault(s => StatusCode.IsBad(s));
        var rows = ids.Select((id, i) => new ClientResultRow(id.ToString(), DescribeStatus(writeResults[i]),
            ValueConverter.Format(writes[i].Value.WrappedValue.AsBoxedObject()))).ToList();
        if (StatusCode.IsBad(bad)) throw new ServiceResultException(bad.Code, $"Write rejected: {DescribeStatus(bad)}");
        return rows;
    }

    public Task<IReadOnlyList<BrowsedTag>> BrowseTagsAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => BrowseTagsCoreAsync(cancellationToken), cancellationToken);

    private async Task<IReadOnlyList<BrowsedTag>> BrowseTagsCoreAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var session = await EnsureSessionAsync(ct);
            var found = new List<(ReferenceDescription Ref, NodeId Id, string Path, int Depth)>();
            var visited = new HashSet<NodeId> { ObjectIds.ObjectsFolder };
            await BrowseRecursiveAsync(session, ObjectIds.ObjectsFolder, "", 0, 10, found, ct, strict: true, visited);
            var variables = found.Where(f => f.Ref.NodeClass == NodeClass.Variable).ToList();
            var tags = new List<BrowsedTag>(variables.Count);
            // Bound requests so a large namespace does not exceed typical server operation limits.
            foreach (var batch in variables.Chunk(100))
            {
                var requests = batch.SelectMany(f => new[]
                {
                    new ReadValueId { NodeId = f.Id, AttributeId = Attributes.DataType },
                    new ReadValueId { NodeId = f.Id, AttributeId = Attributes.ValueRank },
                    new ReadValueId { NodeId = f.Id, AttributeId = Attributes.UserAccessLevel },
                }).ToArray();
                var response = await session.ReadAsync(null, 0, TimestampsToReturn.Neither, requests, ct);
                var values = response.Results.ToArray();
                ClientBase.ValidateResponse<ReadValueId, DataValue>((IReadOnlyList<DataValue>)values, (IReadOnlyList<ReadValueId>)requests);
                for (int i = 0; i < batch.Length; i++)
                {
                    var typeValue = values[i * 3];
                    var rankValue = values[i * 3 + 1];
                    var accessValue = values[i * 3 + 2];
                    var problems = new List<string>();
                    TagDataType? type = null;
                    if (StatusCode.IsGood(typeValue.StatusCode) && typeValue.WrappedValue.AsBoxedObject() is NodeId typeId &&
                        typeId.NamespaceIndex == 0 && typeId.Identifier is uint id)
                        type = TagType((BuiltInType)id);
                    if (type == null) problems.Add("Unsupported or unavailable data type");
                    if (!StatusCode.IsGood(rankValue.StatusCode) || rankValue.WrappedValue.AsBoxedObject() is not int rank)
                    {
                        type = null;
                        problems.Add("Value rank unavailable");
                    }
                    else if (rank != ValueRanks.Scalar)
                    {
                        type = null;
                        problems.Add("Only scalar values are supported");
                    }
                    bool? canRead = null, canWrite = null;
                    if (StatusCode.IsGood(accessValue.StatusCode) && accessValue.WrappedValue.AsBoxedObject() is byte access)
                    {
                        canRead = (access & AccessLevels.CurrentRead) != 0;
                        canWrite = (access & AccessLevels.CurrentWrite) != 0;
                    }
                    else problems.Add("User access level unavailable");
                    var entry = batch[i];
                    tags.Add(new BrowsedTag(entry.Ref.DisplayName.Text ?? entry.Id.ToString(), entry.Path,
                        entry.Id.ToString(), type, canRead, canWrite,
                        problems.Count == 0 ? null : string.Join("; ", problems)));
                }
            }
            return tags;
        }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<ClientResultRow>> BrowseAsync(Session session, OpcUaClientRequest r, CancellationToken ct)
    {
        var parsed = ParseNodeIds(r.NodeIds, required: false);
        var start = parsed.Count == 0 ? ObjectIds.ObjectsFolder : parsed[0];
        var found = new List<(ReferenceDescription Ref, NodeId Id, string Path, int Depth)>();
        await BrowseRecursiveAsync(session, start, "", 0, Math.Clamp(r.BrowseDepth, 1, 10), found, ct);

        var variableIds = found.Where(f => f.Ref.NodeClass == NodeClass.Variable).Select(f => f.Id).ToList();
        var values = variableIds.Count > 0 ? await ReadValuesAsync(session, variableIds, ct) : [];
        var valueById = variableIds.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => values[x.i]);

        // Indented display names read as a tree; the full path is in the NodeId column.
        return found.Select(f =>
        {
            string indent = new string(' ', f.Depth * 2);
            string name = f.Ref.DisplayName.Text ?? f.Id.ToString();
            if (f.Ref.NodeClass == NodeClass.Variable && valueById.TryGetValue(f.Id, out var dv))
                return new ClientResultRow(indent + name, f.Id.ToString(), FormatValue(dv)) { Typed = Scalar(dv) };
            return new ClientResultRow(indent + name + "/", f.Id.ToString(), $"({f.Ref.NodeClass})");
        }).ToList();
    }

    private async Task BrowseRecursiveAsync(Session session, NodeId node, string path, int depth, int maxDepth,
        List<(ReferenceDescription, NodeId, string, int)> found, CancellationToken ct, bool strict = false, HashSet<NodeId>? visited = null)
    {
        if (!strict && (depth >= maxDepth || found.Count > 5000)) return;

        var description = new BrowseDescription
        {
            NodeId = node,
            BrowseDirection = BrowseDirection.Forward,
            ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
            IncludeSubtypes = true,
            NodeClassMask = (uint)(NodeClass.Object | NodeClass.Variable),
            ResultMask = (uint)BrowseResultMask.All,
        };
        Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Tx, Remote, $"Browse {node}"));
        var response = await session.BrowseAsync(null, null, 0, [description], ct);
        var result = response.Results[0];
        if (strict && StatusCode.IsBad(result.StatusCode)) throw new ServiceResultException(result.StatusCode);
        var references = result.References.ToList();
        var continuation = result.ContinuationPoint;
        while (continuation is { Length: > 0 })
        {
            var next = await session.BrowseNextAsync(null, false, [continuation], ct);
            if (strict && StatusCode.IsBad(next.Results[0].StatusCode)) throw new ServiceResultException(next.Results[0].StatusCode);
            references.AddRange(next.Results[0].References.ToList());
            continuation = next.Results[0].ContinuationPoint;
        }
        Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Rx, Remote, $"Browse → {references.Count} references"));

        foreach (var reference in references)
        {
            var id = ExpandedNodeId.ToNodeId(reference.NodeId, session.NamespaceUris);
            if (id.IsNull)
            {
                if (strict) throw new InvalidOperationException($"Cannot resolve browse reference '{reference.NodeId}'.");
                continue;
            }
            if (id == ObjectIds.Server) continue; // the standard Server object is huge and not interesting here
            if (!strict && node == ObjectIds.ObjectsFolder && id.NamespaceIndex == 0) continue;
            if (strict && visited != null && !visited.Add(id)) continue;
            if (strict && depth >= maxDepth) throw new InvalidOperationException("The OPC UA namespace exceeds the browse depth limit.");
            string name = reference.DisplayName.Text ?? id.ToString();
            string childPath = path.Length == 0 ? name : $"{path}/{name}";
            found.Add((reference, id, childPath, depth));
            if (strict && found.Count > 5000)
                throw new InvalidOperationException("The OPC UA namespace exceeds the 5,000-node browse limit.");
            if (reference.NodeClass == NodeClass.Object || strict && reference.NodeClass == NodeClass.Variable)
                await BrowseRecursiveAsync(session, id, childPath, depth + 1, maxDepth, found, ct, strict, visited);
        }
    }

    private async Task<IReadOnlyList<ClientResultRow>> SubscribeAsync(Session session, OpcUaClientRequest r, CancellationToken ct)
    {
        var ids = ParseNodeIds(r.NodeIds, required: true);
        string key = $"{r.SamplingIntervalMs}|{string.Join(",", ids)}";

        if (_subscription == null || key != _subscriptionKey)
        {
            if (_subscription != null)
            {
                await session.RemoveSubscriptionAsync(_subscription, ct);
                _subscription = null;
            }
            _subscriptionValues.Clear();

            var subscription = new Subscription(OpcUaConfiguration.Telemetry)
            {
                DisplayName = "ProtoSim",
                PublishingEnabled = true,
                PublishingInterval = r.SamplingIntervalMs,
                KeepAliveCount = 10,
                LifetimeCount = 100,
            };
            foreach (var id in ids)
            {
                var item = new MonitoredItem(subscription.DefaultItem)
                {
                    StartNodeId = id,
                    AttributeId = Attributes.Value,
                    DisplayName = id.ToString(),
                    SamplingInterval = r.SamplingIntervalMs,
                    QueueSize = 1,
                    DiscardOldest = true,
                };
                string name = id.ToString();
                item.Notification += (monitored, _) =>
                {
                    foreach (var value in monitored.DequeueValues())
                        _subscriptionValues.AddOrUpdate(name, (value, 1), (_, old) => (value, old.Updates + 1));
                };
                subscription.AddItem(item);
            }

            session.AddSubscription(subscription);
            Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Tx, Remote, $"CreateSubscription + {ids.Count} monitored item(s) @ {r.SamplingIntervalMs} ms"));
            await subscription.CreateAsync(ct);
            Log.Add(new TrafficEntry(DateTime.Now, TrafficDirection.Rx, Remote, $"Subscription {subscription.Id} created"));
            _subscription = subscription;
            _subscriptionKey = key;
        }

        return ids.Select(id =>
        {
            string name = id.ToString();
            return _subscriptionValues.TryGetValue(name, out var v)
                ? new ClientResultRow(name, $"{Describe(v.Value)} · {v.Updates} updates", FormatValue(v.Value)) { Typed = Scalar(v.Value) }
                : new ClientResultRow(name, "waiting for first notification", "");
        }).ToList();
    }

    /// <summary>Maps an OPC UA built-in type to the closest tag type (null when not a simple scalar).</summary>
    private static TagDataType? TagType(BuiltInType type) => type switch
    {
        BuiltInType.Boolean => TagDataType.Bool,
        BuiltInType.SByte or BuiltInType.Int16 => TagDataType.Int16,
        BuiltInType.Byte or BuiltInType.UInt16 => TagDataType.UInt16,
        BuiltInType.Int32 => TagDataType.Int32,
        BuiltInType.UInt32 => TagDataType.UInt32,
        BuiltInType.Int64 => TagDataType.Int64,
        BuiltInType.UInt64 => TagDataType.UInt64,
        BuiltInType.Float => TagDataType.Float32,
        BuiltInType.Double => TagDataType.Float64,
        BuiltInType.String => TagDataType.String,
        _ => null,
    };
}
