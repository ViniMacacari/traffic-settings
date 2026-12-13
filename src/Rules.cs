using System.Collections.Generic;
using System.Linq;
using Colossal.Serialization.Entities;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Flags = Game.Net.CarLaneFlags;

namespace TrafficSettings
{
    /// <summary>
    /// What the player decided for one movement of a junction. The rules live on the junction node
    /// and are saved with the city. The game rebuilds the lanes of a junction whenever something
    /// near it changes, and that rebuild knows nothing about these choices, so the mod puts them
    /// back every time.
    /// </summary>
    [InternalBufferCapacity(0)]
    public struct JunctionRule : IBufferElementData, ISerializable
    {
        public PathNode m_Start;      // where the movement leaves the incoming lane
        public PathNode m_End;        // where it joins the outgoing lane
        public Flags m_Flags;         // the Forbidden and priority bits the movement must keep
        public bool m_Created;        // a connection the mod added, to be created again when missing

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            PathNode start = m_Start;
            writer.Write(start);
            PathNode end = m_End;
            writer.Write(end);
            uint flags = (uint)m_Flags;
            writer.Write(flags);
            bool created = m_Created;
            writer.Write(created);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out m_Start);
            reader.Read(out m_End);
            reader.Read(out uint flags);
            m_Flags = (Flags)flags;
            reader.Read(out m_Created);
        }
    }

    public partial class JunctionSystem
    {
        private const Flags Kept = Flags.Forbidden | Priority;
        private EntityQuery ruled;
        private float nextEnforce;
        // Connections created by the mod that the rules do not hold yet, per junction.
        private readonly HashSet<(Entity node, PathNode start, PathNode end)> made =
            new HashSet<(Entity, PathNode, PathNode)>();
        private readonly Dictionary<(Entity node, PathNode start, PathNode end), int> attempts =
            new Dictionary<(Entity, PathNode, PathNode), int>();
        private readonly Queue<(Entity node, Entity input, Entity exit)> recreate =
            new Queue<(Entity, Entity, Entity)>();

        private void CreateRuleQuery()
        {
            ruled = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<JunctionRule>(), ComponentType.ReadOnly<Node>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
        }

        /// <summary>Stores the current state of every movement of the junction as its rules.</summary>
        private void Remember(Entity node)
        {
            if (!IsJunction(node)) return;
            var created = new HashSet<(PathNode, PathNode)>();
            if (EntityManager.HasBuffer<JunctionRule>(node))
                foreach (var rule in EntityManager.GetBuffer<JunctionRule>(node, true))
                    if (rule.m_Created) created.Add((rule.m_Start, rule.m_End));
            foreach (var item in made)
                if (item.node == node) created.Add((item.start, item.end));
            made.RemoveWhere(item => item.node == node);

            var rules = new List<JunctionRule>();
            foreach (var lane in Movements(node))
            {
                if (!Physical(lane)) continue;
                var path = Path(lane);
                rules.Add(new JunctionRule { m_Start = path.m_StartNode, m_End = path.m_EndNode,
                    m_Flags = Read(lane) & Kept, m_Created = created.Remove((path.m_StartNode, path.m_EndNode)) });
            }
            // A connection asked for a moment ago may not be linked to the junction yet.
            foreach (var pair in created)
                rules.Add(new JunctionRule { m_Start = pair.Item1, m_End = pair.Item2, m_Created = true });

            var buffer = EntityManager.HasBuffer<JunctionRule>(node)
                ? EntityManager.GetBuffer<JunctionRule>(node) : EntityManager.AddBuffer<JunctionRule>(node);
            buffer.Clear();
            foreach (var rule in rules) buffer.Add(rule);
        }

        /// <summary>Puts the stored rules back on junctions whose lanes the game has rebuilt.</summary>
        private void Enforce()
        {
            if (UnityEngine.Time.unscaledTime < nextEnforce) return;
            nextEnforce = UnityEngine.Time.unscaledTime + 0.5f;
            if (ruled.IsEmptyIgnoreFilter) return;
            using var nodes = ruled.ToEntityArray(Allocator.Temp);
            foreach (var node in nodes)
            {
                try
                {
                    // Leave alone a junction the player is in the middle of changing.
                    if (node == junction && (pendingExit != Entity.Null || createdLane != Entity.Null)) continue;
                    EnforceNode(node);
                }
                catch (System.Exception error)
                {
                    Mod.Log.Error($"Falha ao reaplicar regras em {node}: {error}");
                }
            }
        }

        private void EnforceNode(Entity node)
        {
            if (!Live(node) || EntityManager.HasComponent<Updated>(node)) return;
            if (!IsJunction(node))
            {
                // No longer a junction of three roads: the rules have nothing to hold on to.
                EntityManager.RemoveComponent<JunctionRule>(node);
                return;
            }
            var all = Movements(node);
            // Wait until the game has finished with the lanes it is rebuilding.
            if (all.Any(e => EntityManager.HasComponent<Updated>(e) || EntityManager.HasComponent<Created>(e))) return;
            var lanes = new Dictionary<(PathNode, PathNode), Entity>();
            foreach (var lane in all)
                if (Physical(lane)) lanes[(Path(lane).m_StartNode, Path(lane).m_EndNode)] = lane;
            bool signals = EntityManager.HasComponent<TrafficLights>(node)
                || all.Any(e => (Read(e) & Flags.TrafficLights) != 0);

            var rules = EntityManager.GetBuffer<JunctionRule>(node, true).ToNativeArray(Allocator.Temp);
            var forbid = new Dictionary<Entity, Flags>();
            var priority = new Dictionary<Entity, Flags>();
            var stale = new List<int>();
            for (int i = 0; i < rules.Length; i++)
            {
                var rule = rules[i];
                var key = (node, rule.m_Start, rule.m_End);
                if (lanes.TryGetValue((rule.m_Start, rule.m_End), out var lane))
                {
                    attempts.Remove(key);
                    var now = Read(lane);
                    if ((now & Flags.Forbidden) != (rule.m_Flags & Flags.Forbidden))
                        forbid[lane] = rule.m_Flags & Flags.Forbidden;
                    if (!signals && (now & Priority) != (rule.m_Flags & Priority))
                        priority[lane] = rule.m_Flags & Priority;
                    continue;
                }
                // The movement is gone. Create it again when the mod made it and both ends remain.
                var input = rule.m_Created ? lanes.FirstOrDefault(p => p.Key.Item1.Equals(rule.m_Start)).Value : Entity.Null;
                var exit = rule.m_Created ? lanes.FirstOrDefault(p => p.Key.Item2.Equals(rule.m_End)).Value : Entity.Null;
                attempts.TryGetValue(key, out int tries);
                if (input == Entity.Null || exit == Entity.Null || tries >= 3 || !CanConnect(node, input, exit))
                {
                    stale.Add(i);
                    attempts.Remove(key);
                    continue;
                }
                attempts[key] = tries + 1;
                recreate.Enqueue((node, input, exit));
            }
            rules.Dispose();

            bool changed = false;
            if (forbid.Count > 0) changed |= ChangeConnections(all, forbid, node, false);
            if (priority.Count > 0) changed |= Apply(priority, Priority, false);
            if (changed)
            {
                arrowUpdates.Add(node);
                Mod.Log.Info($"Regras reaplicadas no cruzamento {node}: {forbid.Count} conexões, {priority.Count} prioridades.");
            }
            if (stale.Count > 0)
            {
                var buffer = EntityManager.GetBuffer<JunctionRule>(node);
                for (int i = stale.Count - 1; i >= 0; i--) buffer.RemoveAt(stale[i]);
                if (buffer.Length == 0) EntityManager.RemoveComponent<JunctionRule>(node);
                Mod.Log.Info($"Regras descartadas no cruzamento {node}: {stale.Count} (a via mudou).");
            }
        }
    }
}
