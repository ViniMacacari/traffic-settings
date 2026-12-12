using System.Collections.Generic;
using System.Linq;
using Colossal.Mathematics;
using Game.Net;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using Buffer = Game.Rendering.OverlayRenderSystem.Buffer;

namespace TrafficSettings
{
    public partial class JunctionSystem
    {
        private static readonly Color Allowed = new Color(0.02f, 0.81f, 1f, 0.94f);
        private static readonly Color Restricted = new Color(1f, 0.08f, 0.15f, 1f);

        private static void DrawMovement(Buffer buffer, Bezier4x3 curve, bool dashed)
        {
            if (!math.all(math.isfinite(curve.a) & math.isfinite(curve.b)
                & math.isfinite(curve.c) & math.isfinite(curve.d))) return;
            if (!dashed)
            {
                buffer.DrawCurve(Allowed, curve, 0.34f);
                return;
            }

            for (int i = 0; i < 4; i++)
            {
                var range = new float2(i + 0.15f, i + 0.78f) / 4f;
                buffer.DrawCurve(Restricted, MathUtils.Cut(curve, range), 0.26f);
            }
        }

        private void DrawPriorities(Camera camera, List<object> marks, List<Entity> lanes)
        {
            foreach (var entry in lanes.GroupBy(e => Path(e).m_StartNode))
            {
                var first = entry.First();
                var rules = entry.Select(e => Rule(Read(e))).Distinct().ToArray();
                string rule = rules.Length == 1 ? rules[0] : "mixed";
                var curve = EntityManager.GetComponentData<Curve>(first).m_Bezier;
                var forward = math.normalizesafe(curve.b - curve.a);
                if (!math.all(math.isfinite(curve.a) & math.isfinite(forward)) || math.lengthsq(forward) < 0.5f) continue;
                var sign = curve.a - forward * 3.7f;
                marks.Add(new { id = Key(first), point = Project(camera, sign), kind = "lane", rule });
            }
        }
    }
}