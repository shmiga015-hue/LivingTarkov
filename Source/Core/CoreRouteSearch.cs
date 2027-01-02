using System;
using System.Collections.Generic;

namespace LivingTarkov.Core;

// Our own bounded incremental search (unit-cost or A*) over directed, authored video-game map
// links. No game object, position mutation, or native pathfinder is used.
public readonly record struct CoreRouteNode(int Id, float X, float Y, float Z)
{
    public bool Valid => Id >= 0 && float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z);
    public double Distance(CoreRouteNode b)
    {
        double x = X - (double)b.X, y = Y - (double)b.Y, z = Z - (double)b.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }
}
public enum CoreRouteResult { Searching, Found, NoPath, Budget, Incomplete, PolicyFiltered }

public sealed class CoreRouteSearch
{
    private readonly CoreRouteNode _start, _goal;
    private readonly int _nodeCap, _expansionCap, _edgeCap;
    private readonly Dictionary<int, CoreRouteNode> _nodes = new();
    private readonly Dictionary<int, double> _cost = new();
    private readonly Dictionary<int, int> _previous = new();
    private readonly HashSet<int> _closed = new();
    private readonly PriorityQueue<int, double> _frontier = new();
    private CoreRouteNode? _current;
    private bool _missing, _policyFiltered;
    private readonly double _maxEdgeLength;
    private readonly bool _segmentFirst;
    public int FilteredLongEdges { get; private set; }
    public CoreRouteResult Result { get; private set; }
    public int Expansions { get; private set; }
    public int Edges { get; private set; }
    public CoreRouteNode[] Route { get; private set; } = Array.Empty<CoreRouteNode>();

    public CoreRouteSearch(CoreRouteNode start, CoreRouteNode goal, int nodeCap = 256, int expansionCap = 128, int edgeCap = 768, double maxEdgeLength = 5000, bool segmentFirst = false)
    {
        _start = start; _goal = goal;
        _maxEdgeLength = double.IsFinite(maxEdgeLength) && maxEdgeLength > 0 ? Math.Min(5000, maxEdgeLength) : 5000;
        _segmentFirst = segmentFirst;
        _nodeCap = Math.Clamp(nodeCap, 2, 256); _expansionCap = Math.Clamp(expansionCap, 1, 128);
        _edgeCap = Math.Clamp(edgeCap, 1, 768);
        if (!start.Valid || !goal.Valid) { Result = CoreRouteResult.Incomplete; return; }
        _nodes[start.Id] = start; _cost[start.Id] = 0;
        _frontier.Enqueue(start.Id, Priority(start, 0));
    }

    public bool BeginNext(out CoreRouteNode node)
    {
        node = default;
        if (Result != CoreRouteResult.Searching || _current.HasValue) return false;
        for (int i = 0; i < 16; i++)
        {
            if (!_frontier.TryDequeue(out int id, out double priority))
            { Result = _missing ? CoreRouteResult.Incomplete : _policyFiltered ? CoreRouteResult.PolicyFiltered : CoreRouteResult.NoPath; return false; }
            if (_closed.Contains(id) || !_nodes.TryGetValue(id, out node) || !_cost.TryGetValue(id, out double g) ||
                priority > Priority(node, g) + .00001) continue;
            if (id == _goal.Id)
            {
                // Ensure the supplied goal identity has the same position.
                if (node.Distance(_goal) > .25) { Result = CoreRouteResult.Incomplete; return false; }
                BuildRoute(id); return false;
            }
            if (Expansions >= _expansionCap) { Result = CoreRouteResult.Budget; return false; }
            _current = node;
            Expansions++;
            return true;
        }
        return false; // another bounded slice may remove stale entries
    }

    public void AddNeighbor(CoreRouteNode neighbor)
    {
        if (Result != CoreRouteResult.Searching || !_current.HasValue) return;
        var from = _current.Value;
        if (++Edges > _edgeCap) { Result = CoreRouteResult.Budget; return; }
        if (!neighbor.Valid) { _missing = true; return; }
        if (neighbor.Id == from.Id) return;
        if (_nodes.TryGetValue(neighbor.Id, out var existing) && existing.Distance(neighbor) > .25)
        { _missing = true; return; }
        if (_closed.Contains(neighbor.Id)) return;
        double length = from.Distance(neighbor);
        if (!double.IsFinite(length)) { _missing = true; return; }
        if (length > _maxEdgeLength) { _policyFiltered = true; FilteredLongEdges++; return; }
        double cost = _cost[from.Id] + (_segmentFirst ? 1 : Math.Max(.001, length));
        if (_cost.TryGetValue(neighbor.Id, out double old) && old <= cost) return;
        if (!_nodes.ContainsKey(neighbor.Id) && _nodes.Count >= _nodeCap) { Result = CoreRouteResult.Budget; return; }
        _nodes[neighbor.Id] = neighbor;
        _cost[neighbor.Id] = cost;
        _previous[neighbor.Id] = from.Id;
        _frontier.Enqueue(neighbor.Id, Priority(neighbor, cost));
    }

    private double Priority(CoreRouteNode node, double cost) =>
        _segmentFirst ? cost : cost + node.Distance(_goal);

    public void MissingEdge() => _missing = true;
    public void EndNode()
    {
        if (_current.HasValue) _closed.Add(_current.Value.Id);
        _current = null;
    }

    private void BuildRoute(int id)
    {
        var path = new List<CoreRouteNode>();
        for (int i = 0; i < _nodeCap; i++)
        {
            if (!_nodes.TryGetValue(id, out var node)) break;
            path.Add(node);
            if (id == _start.Id)
            { path.Reverse(); Route = path.ToArray(); Result = CoreRouteResult.Found; return; }
            if (!_previous.TryGetValue(id, out id)) break;
        }
        Result = CoreRouteResult.Incomplete;
    }
}
