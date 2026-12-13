using System.Collections.Generic;
using System.Linq;
using Colossal.UI.Binding;
using Game;
using Game.Common;
using Game.Net;
using Game.Rendering;
using Game.Tools;
using Game.UI;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Flags = Game.Net.CarLaneFlags;

namespace TrafficSettings
{
    public partial class JunctionSystem : UISystemBase
    {
        // UISystemBase enables this system on preload using this mode mask.
        public override GameMode gameMode => GameMode.Game;

        private const string Group = "TrafficSettings";
        private const Flags Priority = Flags.Yield | Flags.Stop | Flags.RightOfWay;
        private const Flags Unsupported = Flags.Roundabout | Flags.SideConnection | Flags.Runway;
        private EntityQuery nodes;
        private CameraUpdateSystem cameras;
        private OverlayRenderSystem overlays;
        private ValueBinding<string> state;
        private readonly Queue<string> commands = new Queue<string>();
        private readonly List<Entity> nearby = new List<Entity>();
        private Entity junction;
        private Entity source;
        private string mode = "";
        private float nextScan;
        private string message = "";
        private string feedback;
        private Entity pendingExit;
        private Entity createdLane;

        protected override void OnCreate()
        {
            base.OnCreate();
            cameras = World.GetOrCreateSystemManaged<CameraUpdateSystem>();
            overlays = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            nodes = GetEntityQuery(new EntityQueryDesc {
                All = new[] { ComponentType.ReadOnly<Node>(), ComponentType.ReadOnly<ConnectedEdge>(),
                              ComponentType.ReadOnly<SubLane>() },
                None = new[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
            });
            CreateRuleQuery();
            AddBinding(state = new ValueBinding<string>(Group, "state", "{}"));
            AddBinding(new TriggerBinding<string>(Group, "command", commands.Enqueue));
        }

        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode newMode)
        {
            base.OnGamePreload(purpose, newMode);
            commands.Clear();
            arrowUpdates.Clear();
            made.Clear();
            attempts.Clear();
            recreate.Clear();
            nextEnforce = 0;
            Reset("");
            state.Update("{}");
        }

        private bool Live(Entity entity) => entity != Entity.Null && EntityManager.Exists(entity)
            && !EntityManager.HasComponent<Deleted>(entity) && !EntityManager.HasComponent<Temp>(entity);

        private bool IsJunction(Entity node)
        {
            if (!Live(node) || !EntityManager.HasComponent<Node>(node)
                || !EntityManager.HasBuffer<ConnectedEdge>(node) || !EntityManager.HasBuffer<SubLane>(node))
                return false;
            int roads = 0;
            foreach (var link in EntityManager.GetBuffer<ConnectedEdge>(node, true))
                if (Live(link.m_Edge) && EntityManager.HasComponent<Road>(link.m_Edge)) roads++;
            return roads >= 3;
        }

        private List<Entity> Movements(Entity node)
        {
            var result = new List<Entity>();
            foreach (var item in EntityManager.GetBuffer<SubLane>(node, true))
            {
                var lane = item.m_SubLane;
                if (Live(lane) && EntityManager.HasComponent<CarLane>(lane)
                    && EntityManager.HasComponent<NodeLane>(lane) && EntityManager.HasComponent<Lane>(lane)
                    && EntityManager.HasComponent<Curve>(lane) && (Read(lane) & Unsupported) == 0)
                    result.Add(lane);
            }
            return result;
        }

        private Flags Read(Entity lane) => EntityManager.GetComponentData<CarLane>(lane).m_Flags;
        private Lane Path(Entity lane) => EntityManager.GetComponentData<Lane>(lane);
        private bool Physical(Entity lane) => !EntityManager.HasComponent<MasterLane>(lane);
        private static string Key(Entity entity) => entity.Index + "." + entity.Version;
        private bool Signals(List<Entity> lanes) => EntityManager.HasComponent<TrafficLights>(junction)
            || lanes.Any(e => (Read(e) & Flags.TrafficLights) != 0);

        private bool IsReturn(Entity lane) => SameArm(lane, lane)
            || (Read(lane) & (Flags.UTurnLeft | Flags.UTurnRight)) != 0;

        // interactive: the change comes from the editor, which is reset when a lane is busy.
        private bool ChangeConnections(List<Entity> lanes, Dictionary<Entity, Flags> changes, Entity node, bool interactive = true)
        {
            if (changes.Count == 0) return false;
            // Resolve the whole batch before updating the shared routing lanes.
            var groups = new HashSet<uint>();
            foreach (var lane in changes.Keys)
                if (EntityManager.HasComponent<SlaveLane>(lane))
                    groups.Add(EntityManager.GetComponentData<SlaveLane>(lane).m_Group);
            foreach (var group in groups)
            {
                bool open = lanes.Any(e => EntityManager.HasComponent<SlaveLane>(e)
                    && EntityManager.GetComponentData<SlaveLane>(e).m_Group == group
                    && (changes.TryGetValue(e, out var next) ? next : Read(e) & Flags.Forbidden) == 0);
                foreach (var lane in lanes)
                    if (EntityManager.HasComponent<MasterLane>(lane)
                        && EntityManager.GetComponentData<MasterLane>(lane).m_Group == group)
                        changes[lane] = open ? 0 : Flags.Forbidden;
            }
            if (!Apply(changes, Flags.Forbidden, interactive)) return false;
            if (node != Entity.Null) arrowUpdates.Add(node);
            return true;
        }

        private bool Apply(Dictionary<Entity, Flags> changes, Flags mask, bool interactive = true)
        {
            var originals = new Dictionary<Entity, CarLane>();
            foreach (var change in changes)
            {
                var lane = change.Key;
                if (!Live(lane) || !EntityManager.HasComponent<CarLane>(lane)
                    || EntityManager.HasComponent<Updated>(lane) || EntityManager.HasComponent<Created>(lane))
                {
                    if (interactive) Reset(mode);
                    return false;
                }
                var car = EntityManager.GetComponentData<CarLane>(lane);
                if ((car.m_Flags & mask) != change.Value) originals.Add(lane, car);
            }

            // Finish structural changes first. An extra route refresh is safe on rollback.
            foreach (var lane in originals.Keys)
                if (!EntityManager.HasComponent<PathfindUpdated>(lane))
                    EntityManager.AddComponent<PathfindUpdated>(lane);

            try
            {
                foreach (var original in originals)
                {
                    var car = original.Value;
                    car.m_Flags = (car.m_Flags & ~mask) | changes[original.Key];
                    EntityManager.SetComponentData(original.Key, car);
                }
            }
            catch
            {
                foreach (var original in originals)
                    if (Live(original.Key) && EntityManager.HasComponent<CarLane>(original.Key))
                        EntityManager.SetComponentData(original.Key, original.Value);
                throw;
            }
            return true;
        }

        private void Reset(string editor)
        {
            feedback = null;
            pendingExit = Entity.Null;
            createdLane = Entity.Null;
            mode = editor;
            junction = source = Entity.Null;
            message = "";
            nearby.Clear();
            nextScan = 0;
        }

        private void Command(string command)
        {
            if (command == "lanes" || command == "priority" || command == "close")
            {
                Reset(command == "close" ? "" : command);
                Mod.Log.Info($"Comando do editor: {command}");
                return;
            }
            if (mode == "") return;
            if (command == "back") { Reset(mode); return; }
            if (pendingExit != Entity.Null) return;
            feedback = null;
            if (command == "clear") { source = Entity.Null; return; }
            if (command == "arrows" && IsJunction(junction))
            {
                arrowUpdates.Add(junction);
                return;
            }
            var args = command.Split(':');
            if (args.Length != 2) return;
            if (junction == Entity.Null)
            {
                var candidate = nearby.FirstOrDefault(e => Key(e) == args[1]);
                if (args[0] == "pick" && IsJunction(candidate)) junction = candidate;
                return;
            }
            if (!IsJunction(junction) || EntityManager.HasComponent<Updated>(junction))
            {
                Reset(mode);
                return;
            }
            var lanes = Movements(junction);
            if (args[0] == "removeReturns" && args[1] == Key(junction))
            {
                var changesByLane = new Dictionary<Entity, Flags>();
                foreach (var lane in lanes)
                    if (Physical(lane) && IsReturn(lane) && (Read(lane) & Flags.Forbidden) == 0)
                        changesByLane[lane] = Flags.Forbidden;
                var edited = junction;
                if (ChangeConnections(lanes, changesByLane, edited)) Remember(edited);
                source = Entity.Null;
                return;
            }
            var target = lanes.FirstOrDefault(e => Physical(e) && Key(e) == args[1]);
            if (target == Entity.Null) return;
            var start = Path(target).m_StartNode;
            if (mode == "lanes")
            {
                if (args[0] == "from")
                {
                    source = target;
                    return;
                }
                if (args[0] == "connect" && lanes.Contains(source))
                {
                    pendingExit = target;
                    return;
                }
                if (args[0] != "toggle" || !lanes.Contains(source)
                    || !Path(source).m_StartNode.Equals(start)) return;
                var edited = junction;
                if (ChangeConnections(lanes, new Dictionary<Entity, Flags> {
                    [target] = ~Read(target) & Flags.Forbidden
                }, edited)) Remember(edited);
                return;
            }
            if (Signals(lanes)) return;
            Flags rule;
            switch (args[0])
            {
                case "stop": rule = Flags.Stop; break;
                case "yield": rule = Flags.Yield; break;
                case "first": rule = Flags.RightOfWay; break;
                case "normal": rule = 0; break;
                default: return;
            }
            var changes = new Dictionary<Entity, Flags>();
            foreach (var lane in lanes)
                if (Physical(lane) && Path(lane).m_StartNode.Equals(start))
                    changes[lane] = rule;
            var node = junction;
            if (!Apply(changes, Priority)) return;
            arrowUpdates.Add(node);
            Remember(node);
        }

        private static float[] Project(Camera camera, float3 point)
        {
            if (!math.all(math.isfinite(point))) return null;
            var p = camera.WorldToViewportPoint(new Vector3(point.x, point.y, point.z));
            if (!(p.z > 0 && p.x >= 0 && p.x <= 1 && p.y >= 0 && p.y <= 1)) return null;
            return new[] { p.x * 100, (1 - p.y) * 100 };
        }

        private void Scan(Camera camera)
        {
            if (UnityEngine.Time.unscaledTime < nextScan) return;
            nextScan = UnityEngine.Time.unscaledTime + 0.45f;
            nearby.Clear();
            using var entities = nodes.ToEntityArray(Allocator.Temp);
            using var positions = nodes.ToComponentDataArray<Node>(Allocator.Temp);
            float3 eye = camera.transform.position;
            for (int i = 0; i < entities.Length; i++)
            {
                var point = positions[i].m_Position;
                if (math.distancesq(eye, point) < 900 * 900 && Project(camera, point) != null
                    && IsJunction(entities[i])) nearby.Add(entities[i]);
            }
        }

        private static string Rule(Flags flags)
        {
            if ((flags & Flags.Stop) != 0) return "stop";
            if ((flags & Flags.Yield) != 0) return "yield";
            if ((flags & Flags.RightOfWay) != 0) return "first";
            return "normal";
        }

        private void DrawJunction(Camera camera, List<object> marks, List<Entity> lanes)
        {
            if (createdLane != Entity.Null)
            {
                bool linked = lanes.Contains(createdLane);
                feedback = linked ? "Conexão criada. Clique em − para bloquear." :
                    "O jogo não registrou a nova conexão.";
                Mod.Log.Info($"Conexão {createdLane} registrada no cruzamento {junction}: {linked}");
                createdLane = Entity.Null;
                Remember(junction);
            }
            if (!lanes.Contains(source)) source = Entity.Null;
            if (lanes.Count == 0) { message = "Sem conexões editáveis aqui."; return; }
            if (mode == "priority")
            {
                if (Signals(lanes)) { message = "O semáforo controla este cruzamento."; return; }
                message = feedback ?? "Clique na placa da faixa para mudar a regra.";
                DrawPriorities(camera, marks, lanes);
                return;
            }
            var buffer = overlays.GetBuffer(out var writers);
            writers.Complete();
            message = source == Entity.Null ? "Escolha uma faixa de entrada." :
                "Escolha a saída. Use + para conectar e − para bloquear.";
            var incoming = lanes.GroupBy(e => Path(e).m_StartNode);
            var exits = lanes.GroupBy(e => Path(e).m_EndNode).ToList();
            foreach (var group in incoming)
            {
                var first = group.First();
                bool selected = source != Entity.Null && group.Key.Equals(Path(source).m_StartNode);
                marks.Add(new { id = Key(first), kind = "from", label = "", selected,
                    point = Project(camera, EntityManager.GetComponentData<Curve>(first).m_Bezier.a) });
                if (source != Entity.Null && !selected) continue;
                foreach (var lane in group)
                {
                    bool blocked = (Read(lane) & Flags.Forbidden) != 0;
                    if (blocked && !IsReturn(lane)) continue;
                    var curve = EntityManager.GetComponentData<Curve>(lane).m_Bezier;
                    DrawMovement(buffer, curve, blocked);
                }
                foreach (var exit in exits)
                {
                    if (group.Any(e => Path(e).m_EndNode.Equals(exit.Key))) continue;
                    var target = exit.FirstOrDefault(e => SameArm(first, e) && CanConnect(first, e));
                    if (target != Entity.Null) DrawMovement(buffer, ReturnCurve(first, target), true);
                }
            }
            if (source == Entity.Null)
            {
                if (feedback != null) message = feedback;
                return;
            }
            var start = Path(source).m_StartNode;
            foreach (var exit in exits)
            {
                var existing = exit.FirstOrDefault(e => Path(e).m_StartNode.Equals(start));
                bool create = existing == Entity.Null;
                var target = create ? exit.FirstOrDefault(e => CanConnect(source, e)) : existing;
                if (target == Entity.Null) continue;
                bool add = create || (Read(target) & Flags.Forbidden) != 0;
                marks.Add(new { id = Key(target), kind = create ? "connect" : "toggle",
                    label = add ? "+" : "−", add,
                    point = Project(camera, EntityManager.GetComponentData<Curve>(target).m_Bezier.d) });
            }
            if (pendingExit != Entity.Null) message = "Criando conexão…";
            else if (feedback != null) message = feedback;
        }

        protected override void OnUpdate()
        {
            try
            {
                UpdateEditor();
            }
            catch (System.Exception error)
            {
                Mod.Log.Error($"Falha no editor {mode}, cruzamento {junction}: {error}");
                commands.Clear();
                Reset("");
                try
                {
                    state.Update("{}");
                }
                catch (System.Exception bindingError)
                {
                    Enabled = false;
                    Mod.Log.Error($"Interface desativada até recarregar a cidade: {bindingError}");
                }
            }
        }

        private void UpdateEditor()
        {
            base.OnUpdate();
            while (commands.Count > 0) Command(commands.Dequeue());
            Enforce();
            if (mode == "") { state.Update("{}"); return; }
            var camera = cameras.activeCamera;
            if (camera == null)
            {
                Reset("");
                state.Update("{}");
                return;
            }
            if (junction != Entity.Null && !IsJunction(junction)) Reset(mode);
            var marks = new List<object>();
            bool hasReturns = false;
            if (junction == Entity.Null)
            {
                Scan(camera);
                foreach (var node in nearby)
                {
                    if (!Live(node) || !EntityManager.HasComponent<Node>(node)) continue;
                    var point = Project(camera, EntityManager.GetComponentData<Node>(node).m_Position);
                    if (point != null) marks.Add(new { id = Key(node), kind = "pick", label = "+", point });
                }
                message = marks.Count == 0 ? "Aproxime a câmera de um cruzamento." : "Selecione um cruzamento.";
            }
            else
            {
                var lanes = Movements(junction).Where(Physical).ToList();
                hasReturns = lanes.Any(lane => IsReturn(lane) && (Read(lane) & Flags.Forbidden) == 0);
                DrawJunction(camera, marks, lanes);
            }
            state.Update(JsonConvert.SerializeObject(new { mode, message, marks, hasReturns, nodeId = Key(junction),
                selected = junction != Entity.Null, hasSource = source != Entity.Null }));
        }
    }
}
