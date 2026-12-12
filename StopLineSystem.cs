using System.Collections.Generic;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using PathNode = Game.Pathfind.PathNode;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using PrefabRef = Game.Prefabs.PrefabRef;
using NetLaneData = Game.Prefabs.NetLaneData;
using SecondaryNetLane = Game.Prefabs.SecondaryNetLane;
using SecondaryNetLaneFlags = Game.Prefabs.SecondaryNetLaneFlags;

namespace TrafficSettings
{
    // SecondaryLaneSystem merges adjacent optional and required stop bars.
    // Clip the resulting paint before the game registers the secondary lanes.
    public partial class StopLineSystem : GameSystemBase
    {
        private EntityQuery markings;
        private const CarLaneFlags StopMask = CarLaneFlags.Stop | CarLaneFlags.TrafficLights
            | CarLaneFlags.LevelCrossing;

        protected override void OnCreate()
        {
            base.OnCreate();
            markings = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<SecondaryLane>(), ComponentType.ReadOnly<Owner>(),
                    ComponentType.ReadOnly<Curve>(), ComponentType.ReadOnly<PrefabRef>(), ComponentType.ReadOnly<Lane>() },
                Any = new[] { ComponentType.ReadOnly<Created>(), ComponentType.ReadOnly<Updated>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
            RequireForUpdate(markings);
        }

        protected override void OnUpdate()
        {
            using var entities = markings.ToEntityArray(Allocator.TempJob);
            var byRoad = new Dictionary<Entity, List<Entity>>();
            foreach (var entity in entities)
            {
                var road = EntityManager.GetComponentData<Owner>(entity).m_Owner;
                if (!EntityManager.HasComponent<Road>(road) || !EntityManager.HasComponent<Edge>(road)
                    || !EntityManager.HasBuffer<SubLane>(road)
                    || EntityManager.HasComponent<Deleted>(road) || EntityManager.HasComponent<Temp>(road)) continue;
                if (!byRoad.TryGetValue(road, out var list)) byRoad.Add(road, list = new List<Entity>());
                list.Add(entity);
            }
            foreach (var pair in byRoad)
            {
                try { ClipRoad(pair.Key, pair.Value); }
                catch (System.Exception error) { Mod.Log.Error($"Erro na pintura de Pare em {pair.Key}: {error}"); }
            }
        }

        private struct Approach
        {
            public float2 center;
            public float2 forward;
            public float width;
            public bool stop;
        }

        private void ClipRoad(Entity road, List<Entity> updated)
        {
            var approaches = new Dictionary<Entity, List<Approach>>();
            int nextIndex = 0;
            foreach (var item in EntityManager.GetBuffer<SubLane>(road, true))
            {
                var lane = item.m_SubLane;
                if (!EntityManager.HasComponent<Lane>(lane) || EntityManager.HasComponent<Deleted>(lane)) continue;
                if (EntityManager.HasComponent<SecondaryLane>(lane))
                {
                    nextIndex = math.max(nextIndex, EntityManager.GetComponentData<Lane>(lane).m_EndNode.GetLaneIndex() + 1);
                    continue;
                }
                if (!EntityManager.HasComponent<EdgeLane>(lane) || !EntityManager.HasComponent<CarLane>(lane)
                    || EntityManager.HasComponent<MasterLane>(lane)
                    || !EntityManager.HasComponent<Curve>(lane) || !EntityManager.HasComponent<PrefabRef>(lane)) continue;
                var prefab = EntityManager.GetComponentData<PrefabRef>(lane).m_Prefab;
                if (!EntityManager.HasBuffer<SecondaryNetLane>(prefab) || !EntityManager.HasComponent<NetLaneData>(prefab)) continue;
                var curve = EntityManager.GetComponentData<Curve>(lane).m_Bezier;
                var approach = new Approach {
                    center = curve.d.xz,
                    forward = math.normalizesafe((curve.d - curve.c).xz),
                    width = EntityManager.GetComponentData<NetLaneData>(prefab).m_Width,
                    stop = (EntityManager.GetComponentData<CarLane>(lane).m_Flags & StopMask) != 0
                };
                foreach (var paint in EntityManager.GetBuffer<SecondaryNetLane>(prefab, true))
                {
                    const SecondaryNetLaneFlags bar = SecondaryNetLaneFlags.Crossing | SecondaryNetLaneFlags.RequireStop;
                    if ((paint.m_Flags & bar) != bar) continue;
                    if (!approaches.TryGetValue(paint.m_Lane, out var entries))
                        approaches.Add(paint.m_Lane, entries = new List<Approach>());
                    entries.Add(approach);
                }
            }
            if (approaches.Count == 0) return;
            foreach (var lane in updated)
                nextIndex = math.max(nextIndex, EntityManager.GetComponentData<Lane>(lane).m_EndNode.GetLaneIndex() + 1);

            foreach (var line in updated)
            {
                var prefab = EntityManager.GetComponentData<PrefabRef>(line);
                if (!approaches.TryGetValue(prefab.m_Prefab, out var entries) || entries.Count < 2) continue;
                var curve = EntityManager.GetComponentData<Curve>(line).m_Bezier;
                var spans = StopSpans(curve, entries);
                if (spans.Count == 0 || nextIndex + 3 * (spans.Count - 1) > ushort.MaxValue) continue;

                // Non-adjacent stopping lanes need separate pieces of the same native marking.
                for (int i = 1; i < spans.Count; i++)
                    AddPiece(road, prefab, line, Cut(curve, spans[i]), ref nextIndex);
                EntityManager.SetComponentData(line, Cut(curve, spans[0]));
                Mod.Log.Info($"Linha de Pare ajustada em {road}: {spans.Count} trecho(s).");
            }
        }

        private static List<float2> StopSpans(Bezier4x3 curve, List<Approach> entries)
        {
            var spans = new List<float2>();
            var delta = curve.d.xz - curve.a.xz;
            float length = math.length(delta);
            if (!math.isfinite(length) || length < 1f) return spans;
            var axis = delta / length;
            bool mixed = false;
            foreach (var entry in entries)
            {
                var offset = entry.center - curve.a.xz;
                float center = math.dot(offset, axis);
                if (!math.isfinite(center) || !math.isfinite(entry.width) ||
                    center < 0 || center > length || entry.width <= 0 ||
                    math.abs(math.dot(axis, entry.forward)) > 0.55f ||
                    math.length(offset - center * axis) > 6f) continue;
                if (!entry.stop) { mixed = true; continue; }
                float half = entry.width * 0.5f;
                spans.Add(math.saturate(new float2(center - half, center + half) / length));
            }
            if (!mixed) spans.Clear();
            spans.Sort((a, b) => a.x.CompareTo(b.x));
            for (int i = spans.Count - 1; i > 0; i--)
            {
                if ((spans[i].x - spans[i - 1].y) * length > 0.1f) continue;
                spans[i - 1] = new float2(spans[i - 1].x, math.max(spans[i - 1].y, spans[i].y));
                spans.RemoveAt(i);
            }
            return spans;
        }

        private static Curve Cut(Bezier4x3 original, float2 span)
        {
            var curve = MathUtils.Cut(original, span);
            return new Curve { m_Bezier = curve, m_Length = MathUtils.Length(curve) };
        }

        private void AddPiece(Entity road, PrefabRef prefab, Entity original, Curve curve, ref int index)
        {
            var archetype = EntityManager.GetComponentData<Game.Prefabs.NetLaneArchetypeData>(prefab.m_Prefab).m_LaneArchetype;
            var piece = EntityManager.CreateEntity(archetype: archetype);
            try
            {
                EntityManager.SetComponentData(piece, prefab);
                EntityManager.SetComponentData(piece, curve);
                EntityManager.SetComponentData(piece, new Lane {
                    m_StartNode = new PathNode(new PathNode(road, (ushort)index++), true),
                    m_MiddleNode = new PathNode(new PathNode(road, (ushort)index++), true),
                    m_EndNode = new PathNode(new PathNode(road, (ushort)index++), true)
                });
                EntityManager.AddComponentData(piece, new Owner { m_Owner = road });
                if (EntityManager.HasComponent<Elevation>(original))
                    EntityManager.AddComponentData(piece, EntityManager.GetComponentData<Elevation>(original));
                EntityManager.AddComponent<Created>(piece);
                EntityManager.AddComponent<Updated>(piece);
            }
            catch
            {
                EntityManager.DestroyEntity(piece);
                throw;
            }
        }
    }
}
