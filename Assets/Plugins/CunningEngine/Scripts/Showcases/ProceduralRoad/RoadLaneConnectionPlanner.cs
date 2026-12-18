#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Unity.Splines.Examples
{
    internal sealed class RoadLaneConnectionPlanner
    {
        internal const float StraightLimitDegrees = 30f;
        internal const float UTurnLimitDegrees = 150f;
        internal enum Movement { Straight, Left, Right }
        internal readonly struct Endpoint
        {
            internal readonly int port, lane;
            internal readonly Vector3 position, inward;
            internal readonly bool inbound;
            internal Endpoint(int port, int lane, Vector3 position, Vector3 inward, bool inbound)
            { this.port = port; this.lane = lane; this.position = position; this.inward = inward; this.inbound = inbound; }
        }
        internal readonly struct Connection
        {
            internal readonly int source, target;
            internal readonly Movement movement;
            internal Connection(int source, int target, Movement movement) { this.source = source; this.target = target; this.movement = movement; }
        }
        private sealed class Port
        {
            internal int id;
            internal Vector3 inward;
            internal readonly List<int> incoming = new List<int>(), outgoing = new List<int>();
        }
        private readonly List<Port> ports = new List<Port>();
        private readonly Dictionary<int, int> portIndices = new Dictionary<int, int>();
        private IReadOnlyList<Endpoint> endpoints;
        private Vector3 sortingRight;

        internal void Build(IReadOnlyList<Endpoint> input, List<Connection> output)
        {
            endpoints = input; output.Clear(); portIndices.Clear();
            int count = 0;
            for (int i = 0; i < input.Count; i++)
            {
                var endpoint = input[i];
                Vector3 inward = endpoint.inward; inward.y = 0;
                if (!Finite(endpoint.position) || !Finite(inward) || inward.sqrMagnitude < 1e-10f) continue;
                if (!portIndices.TryGetValue(endpoint.port, out int slot))
                {
                    slot = count++; portIndices.Add(endpoint.port, slot);
                    if (slot == ports.Count) ports.Add(new Port());
                    var fresh = ports[slot]; fresh.id = endpoint.port; fresh.inward = Vector3.zero;
                    fresh.incoming.Clear(); fresh.outgoing.Clear();
                }
                var port = ports[slot]; port.inward += inward.normalized;
                (endpoint.inbound ? port.incoming : port.outgoing).Add(i);
            }
            for (int i = 0; i < count; i++)
            {
                var port = ports[i]; port.inward.Normalize();
                sortingRight = Vector3.Cross(Vector3.up, port.inward);
                port.incoming.Sort(CompareLanes);
                sortingRight = -sortingRight;
                port.outgoing.Sort(CompareLanes);
            }
            for (int i = 0; i < count; i++)
            {
                var from = ports[i]; if (from.incoming.Count == 0) continue;
                for (int j = 0; j < count; j++)
                {
                    var to = ports[j]; if (i == j || to.outgoing.Count == 0) continue;
                    float angle = Vector3.SignedAngle(from.inward, -to.inward, Vector3.up);
                    if (Mathf.Abs(angle) >= UTurnLimitDegrees) continue;
                    if (Mathf.Abs(angle) <= StraightLimitDegrees)
                    {
                        int pairs = Math.Max(from.incoming.Count, to.outgoing.Count);
                        for (int k = 0; k < pairs; k++)
                            output.Add(new Connection(from.incoming[k * from.incoming.Count / pairs],
                                to.outgoing[k * to.outgoing.Count / pairs], Movement.Straight));
                    }
                    else if (angle < 0)
                        output.Add(new Connection(from.incoming[0], to.outgoing[0], Movement.Left));
                    else
                        output.Add(new Connection(from.incoming[from.incoming.Count - 1], to.outgoing[to.outgoing.Count - 1], Movement.Right));
                }
            }
            endpoints = null;
        }

        private int CompareLanes(int a, int b)
        {
            int compare = Vector3.Dot(endpoints[a].position, sortingRight).CompareTo(Vector3.Dot(endpoints[b].position, sortingRight));
            return compare != 0 ? compare : endpoints[a].lane.CompareTo(endpoints[b].lane);
        }
        private static bool Finite(Vector3 value) => !float.IsNaN(value.x) && !float.IsNaN(value.y) && !float.IsNaN(value.z)
            && !float.IsInfinity(value.x) && !float.IsInfinity(value.y) && !float.IsInfinity(value.z);

        internal static void Validate()
        {
            var planner = new RoadLaneConnectionPlanner(); var endpoints = new List<Endpoint>(); var result = new List<Connection>();
            void AddPort(int id, Vector3 inward, int incoming, int outgoing)
            {
                Vector3 right = Vector3.Cross(Vector3.up, inward);
                Vector3 center = -inward * 20;
                for (int i = 0; i < incoming; i++) endpoints.Add(new Endpoint(id, i, center + right * (i + .5f) * 3, inward, true));
                for (int i = 0; i < outgoing; i++) endpoints.Add(new Endpoint(id, incoming + i, center - right * (i + .5f) * 3, inward, false));
            }
            AddPort(0, Vector3.forward, 2, 2); AddPort(1, Vector3.left, 2, 2);
            AddPort(2, Vector3.back, 2, 2); AddPort(3, Vector3.right, 2, 2);
            planner.Build(endpoints, result);
            if (result.Count != 16) throw new InvalidOperationException("Four-way lane routing did not produce eight straight and eight turning connections.");
            var unique = new HashSet<(int, int)>(); int straight = 0, left = 0, rightCount = 0;
            foreach (var connection in result)
            {
                var from = endpoints[connection.source]; var to = endpoints[connection.target];
                if (!from.inbound || to.inbound || from.port == to.port || !unique.Add((connection.source, connection.target)))
                    throw new InvalidOperationException("Invalid traffic direction, U-turn, or duplicate lane connection.");
                if (connection.movement == Movement.Straight) straight++;
                else if (connection.movement == Movement.Left) { left++; if (from.lane != 0 || to.lane != 2) throw new InvalidOperationException("Left turn did not use the inner lanes."); }
                else { rightCount++; if (from.lane != 1 || to.lane != 3) throw new InvalidOperationException("Right turn did not use the outer lanes."); }
            }
            if (straight != 8 || left != 4 || rightCount != 4) throw new InvalidOperationException("Turn classification is incorrect.");
            HashSet<string> Keys()
            {
                var keys = new HashSet<string>();
                foreach (var route in result)
                {
                    var a = endpoints[route.source]; var b = endpoints[route.target];
                    keys.Add(a.port + ":" + a.lane + ">" + b.port + ":" + b.lane + ":" + route.movement);
                }
                return keys;
            }
            var originalKeys = Keys(); endpoints.Reverse(); planner.Build(endpoints, result);
            if (!originalKeys.SetEquals(Keys())) throw new InvalidOperationException("Input enumeration changed lane topology.");
            endpoints.Clear(); AddPort(0, Vector3.forward, 1, 1); AddPort(1, Vector3.back, 1, 1); AddPort(2, Vector3.left, 1, 1);
            planner.Build(endpoints, result);
            if (result.Count != 6) throw new InvalidOperationException("T-junction lost a legal movement.");
            endpoints.Clear(); AddPort(0, Vector3.forward, 1, 0); AddPort(1, Vector3.forward, 0, 1);
            planner.Build(endpoints, result);
            if (result.Count != 0) throw new InvalidOperationException("A reverse-facing exit created an implicit U-turn.");
            endpoints.Clear(); AddPort(0, Vector3.forward, 3, 0); AddPort(1, Vector3.back, 0, 2);
            planner.Build(endpoints, result);
            if (result.Count != 3) throw new InvalidOperationException("Three-to-two lane merge lost an incoming lane.");
            endpoints.Clear(); AddPort(0, Vector3.forward, 2, 0); AddPort(1, Vector3.back, 0, 3);
            planner.Build(endpoints, result);
            if (result.Count != 3) throw new InvalidOperationException("Two-to-three lane split is incomplete.");
            int previousSource = -1, previousTarget = -1;
            foreach (var pair in result)
            {
                int source = endpoints[pair.source].lane, target = endpoints[pair.target].lane;
                if (source < previousSource || target < previousTarget) throw new InvalidOperationException("Lane split crosses lane ranks.");
                previousSource = source; previousTarget = target;
            }
            endpoints.Clear(); AddPort(0, Vector3.forward, 2, 2);
            planner.Build(endpoints, result);
            if (result.Count != 0) throw new InvalidOperationException("Single-port U-turn was generated.");
            endpoints.Clear(); planner.Build(endpoints, result);
            if (result.Count != 0) throw new InvalidOperationException("Removed ports retained stale connections.");
        }
    }
}
#endif
