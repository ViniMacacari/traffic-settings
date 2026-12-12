using System.Collections.Generic;
using Game;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Unity.Entities;
using Flags = Game.Net.CarLaneFlags;

namespace TrafficSettings
{
    // Refresh signs and arrows after lane generation, before SecondaryObjectSystem.
    public partial class ArrowSystem : GameSystemBase
    {
        protected override void OnUpdate()
        {
            World.GetExistingSystemManaged<JunctionSystem>()?.RefreshArrows();
        }
    }

    public partial class JunctionSystem
    {
        private readonly HashSet<Entity> arrowUpdates = new HashSet<Entity>();
        private const Flags Directions = Flags.Forward | Flags.TurnLeft | Flags.TurnRight
            | Flags.GentleTurnLeft | Flags.GentleTurnRight | Flags.UTurnLeft | Flags.UTurnRight;

        internal void RefreshArrows()
        {
            if (arrowUpdates.Count == 0) return;
            foreach (var node in arrowUpdates)
            {
                try
                {
                    if (!IsJunction(node)) continue;
                    int count = UpdateApproaches(node);
                    Mod.Log.Info($"Sinalização solicitada em {node}: {count} faixas de entrada.");
                    if (node == junction)
                        feedback = count > 0 ? "Atualização da sinalização solicitada." : "Nenhuma faixa de entrada encontrada.";
                }
                catch (System.Exception error)
                {
                    Mod.Log.Error($"Falha ao atualizar sinalização em {node}: {error}");
                    if (node == junction) feedback = "Falha ao atualizar a sinalização.";
                }
            }
            arrowUpdates.Clear();
        }

        private int UpdateApproaches(Entity node)
        {
            var allowed = new Dictionary<PathNode, Flags>();
            var priorities = new Dictionary<PathNode, Flags>();
            foreach (var movement in Movements(node))
            {
                if (!Physical(movement)) continue;
                var start = Path(movement).m_StartNode;
                var flags = Read(movement);
                allowed.TryGetValue(start, out var directions);
                // Keep an empty entry when the last movement is blocked.
                if ((flags & Flags.Forbidden) == 0) directions |= flags & Directions;
                allowed[start] = directions;
                // Mixed movements must not impose a single rule on the entire approach.
                var priority = flags & Priority;
                if (priorities.TryGetValue(start, out var previous)) priority &= previous;
                priorities[start] = priority;
            }

            var edges = new HashSet<Entity>();
            int matched = 0;
            foreach (var link in EntityManager.GetBuffer<ConnectedEdge>(node, true))
            {
                var edge = link.m_Edge;
                if (!Live(edge) || !EntityManager.HasComponent<Road>(edge)
                    || !EntityManager.HasBuffer<SubLane>(edge)) continue;
                foreach (var item in EntityManager.GetBuffer<SubLane>(edge, true))
                {
                    var lane = item.m_SubLane;
                    if (!Live(lane) || !Physical(lane) || !EntityManager.HasComponent<EdgeLane>(lane)
                        || !EntityManager.HasComponent<CarLane>(lane) || !EntityManager.HasComponent<Lane>(lane))
                        continue;
                    var end = Path(lane).m_EndNode;
                    if (!allowed.TryGetValue(end, out var arrows)) continue;
                    var car = EntityManager.GetComponentData<CarLane>(lane);
                    car.m_Flags = (car.m_Flags & ~(Directions | Priority)) | arrows | priorities[end];
                    EntityManager.SetComponentData(lane, car);
                    edges.Add(edge);
                    matched++;
                }
            }

            // Native stop/yield objects belong to the junction, arrow decals to the edges.
            // Structural changes invalidate the buffers used by both loops above.
            if (!EntityManager.HasComponent<Updated>(node)) EntityManager.AddComponent<Updated>(node);
            foreach (var edge in edges)
                if (!EntityManager.HasComponent<Updated>(edge)) EntityManager.AddComponent<Updated>(edge);
            return matched;
        }
    }
}
