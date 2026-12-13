using System;
using System.Linq;
using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using NetLaneArchetypeData = Game.Prefabs.NetLaneArchetypeData;
using NetLaneData = Game.Prefabs.NetLaneData;
using PrefabRef = Game.Prefabs.PrefabRef;
using Unity.Entities;
using Unity.Mathematics;
using Flags = Game.Net.CarLaneFlags;

namespace TrafficSettings
{
    // Insert after vanilla lane generation, before references and overlaps are computed.
    public partial class ConnectionSystem : GameSystemBase
    {
        protected override void OnUpdate()
        {
            World.GetExistingSystemManaged<JunctionSystem>()?.ProcessConnection();
        }
    }

    public partial class JunctionSystem
    {
        private bool CanConnect(Entity input, Entity output) => CanConnect(junction, input, output);

        private bool CanConnect(Entity node, Entity input, Entity output)
        {
            const Flags special = Flags.Twoway | Flags.PublicOnly | Flags.LevelCrossing | Flags.TrafficLights;
            return (Read(input) & special) == 0 && (Read(output) & special) == 0
                && !EntityManager.HasComponent<TrafficLights>(node)
                && !EntityManager.HasComponent<LaneSignal>(input)
                && !EntityManager.HasComponent<LaneSignal>(output)
                && !EntityManager.HasComponent<TrackLane>(input)
                && !EntityManager.HasComponent<TrackLane>(output)
                && EntityManager.GetComponentData<CarLane>(input).m_AccessRestriction
                    == EntityManager.GetComponentData<CarLane>(output).m_AccessRestriction;
        }

        private bool SameArm(Entity input, Entity output) =>
            Path(input).m_StartNode.GetOwnerIndex() == Path(output).m_EndNode.GetOwnerIndex();

        private Bezier4x3 ReturnCurve(Entity input, Entity output)
        {
            var from = EntityManager.GetComponentData<Curve>(input).m_Bezier;
            var to = EntityManager.GetComponentData<Curve>(output).m_Bezier;
            float reach = math.distance(from.a, to.d) * (2f / 3f);
            return new Bezier4x3(from.a, from.a + math.normalizesafe(from.b - from.a) * reach,
                to.d - math.normalizesafe(to.d - to.c) * reach, to.d);
        }

        internal void ProcessConnection()
        {
            // Connections the rules ask for again after the game rebuilt a junction.
            while (recreate.Count > 0)
            {
                var job = recreate.Dequeue();
                try
                {
                    if (Create(job.node, job.input, job.exit, out var lane))
                        Mod.Log.Info($"Conexão recriada no cruzamento {job.node}: {lane}");
                }
                catch (Exception error)
                {
                    Mod.Log.Error($"Conexão recriada em {job.node}: {error}");
                }
            }
            if (pendingExit == Entity.Null) return;
            var exit = pendingExit;
            pendingExit = Entity.Null;
            try
            {
                feedback = "Via alterada ou incompatível. Selecione a entrada novamente.";
                if (mode != "lanes") return;
                if (!Create(junction, source, exit, out var lane)) return;
                createdLane = lane;
                feedback = null;
                Mod.Log.Info($"Conexão enviada ao jogo no cruzamento {junction}: {lane}");
            }
            catch (Exception error)
            {
                feedback = "Falha ao criar conexão. Selecione outra saída.";
                Mod.Log.Error($"Conexão em {junction}: {error}");
            }
        }

        // Adds a movement from the incoming lane of `source` to the outgoing lane of `exit`.
        private bool Create(Entity junction, Entity source, Entity exit, out Entity lane)
        {
            lane = Entity.Null;
            {
                if (!IsJunction(junction) || EntityManager.HasComponent<Updated>(junction)) return false;
                var lanes = Movements(junction);
                if (!lanes.Contains(source) || !lanes.Contains(exit) || !CanConnect(junction, source, exit)) return false;
                var start = Path(source).m_StartNode;
                var end = Path(exit).m_EndNode;
                if (lanes.Any(e => Physical(e) && Path(e).m_StartNode.Equals(start)
                    && Path(e).m_EndNode.Equals(end))) return false;

                var input = EntityManager.GetComponentData<Curve>(source).m_Bezier;
                var output = EntityManager.GetComponentData<Curve>(exit).m_Bezier;
                var forward = math.normalizesafe(input.b - input.a);
                var outgoing = math.normalizesafe(output.d - output.c);
                if (math.lengthsq(forward) < 0.5f || math.lengthsq(outgoing) < 0.5f
                    || math.distancesq(input.a, output.d) < 1f) return false;
                bool sameArm = SameArm(source, exit);
                var curve = new Curve { m_Bezier = sameArm ? ReturnCurve(source, exit)
                    : NetUtils.FitCurve(input.a, forward, outgoing, output.d) };
                curve.m_Length = Colossal.Mathematics.MathUtils.Length(curve.m_Bezier);
                if (!math.isfinite(curve.m_Length) || curve.m_Length < 1f) return false;

                var prefab = EntityManager.GetComponentData<PrefabRef>(source);
                if (!EntityManager.HasComponent<NetLaneArchetypeData>(prefab.m_Prefab)
                    || !EntityManager.HasComponent<NetLaneData>(prefab.m_Prefab)) return false;
                var archetype = EntityManager.GetComponentData<NetLaneArchetypeData>(prefab.m_Prefab).m_NodeLaneArchetype;
                var width = EntityManager.GetComponentData<NetLaneData>(prefab.m_Prefab).m_Width;
                var car = EntityManager.GetComponentData<CarLane>(source);
                var destination = EntityManager.GetComponentData<CarLane>(exit);
                if (car.m_AccessRestriction != destination.m_AccessRestriction) return false;
                car.m_Flags &= Priority | Flags.Highway | Flags.ForbidBicycles;
                bool turn = NetUtils.IsTurn(input.a.xz, forward.xz, output.d.xz, -outgoing.xz,
                    out bool right, out bool gentle, out bool uturn);
                if (sameArm || uturn)
                {
                    if (sameArm) right = math.cross(forward, output.d - input.a).y > 0;
                    car.m_Flags |= right ? Flags.UTurnRight : Flags.UTurnLeft;
                }
                else if (turn)
                {
                    car.m_Flags |= right ? Flags.TurnRight : Flags.TurnLeft;
                    if (gentle) car.m_Flags |= right ? Flags.GentleTurnRight : Flags.GentleTurnLeft;
                }
                else car.m_Flags |= Flags.Forward;
                car.m_DefaultSpeedLimit = math.min(car.m_DefaultSpeedLimit, destination.m_DefaultSpeedLimit);
                car.m_SpeedLimit = math.min(car.m_SpeedLimit, destination.m_SpeedLimit);
                car.m_Curviness = NetUtils.CalculateCurviness(curve, width);
                if (!math.isfinite(car.m_Curviness)) return false;
                car.m_BlockageStart = car.m_BlockageEnd = car.m_CautionStart = car.m_CautionEnd = 0;
                car.m_FlowOffset = car.m_LaneCrossCount = 0;
                car.m_CarriagewayGroup = 0;

                // Middle node indices are shared with pedestrian and utility lanes.
                int index = 0;
                foreach (var link in EntityManager.GetBuffer<SubLane>(junction, true))
                {
                    if (!EntityManager.HasComponent<Lane>(link.m_SubLane)) continue;
                    var middle = Path(link.m_SubLane).m_MiddleNode;
                    if (middle.GetOwnerIndex() == junction.Index)
                        index = Math.Max(index, middle.GetLaneIndex() + 1);
                }
                if (index >= ushort.MaxValue) return false;
                var path = new Lane { m_StartNode = start, m_EndNode = end,
                    m_MiddleNode = new PathNode(junction, (ushort)index) };

                lane = EntityManager.CreateEntity(archetype: archetype);
                try
                {
                    EntityManager.SetComponentData(lane, prefab);
                    EntityManager.SetComponentData(lane, path);
                    EntityManager.SetComponentData(lane, new NodeLane());
                    EntityManager.SetComponentData(lane, curve);
                    EntityManager.SetComponentData(lane, car);
                    var owner = new Owner { m_Owner = junction };
                    if (EntityManager.HasComponent<Owner>(lane))
                        EntityManager.SetComponentData(lane, owner);
                    else
                        EntityManager.AddComponentData(lane, owner);
                    EntityManager.AddComponent<Created>(lane);
                    EntityManager.AddComponent<Updated>(lane);
                    EntityManager.AddComponent<Updated>(junction);
                }
                catch
                {
                    EntityManager.DestroyEntity(lane);
                    throw;
                }
                made.Add((junction, start, end));
                arrowUpdates.Add(junction);
                return true;
            }
        }
    }
}
