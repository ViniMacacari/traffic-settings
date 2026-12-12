using Colossal.Logging;
using Game;
using Game.Modding;

namespace TrafficSettings
{
    public sealed class Mod : IMod
    {
        internal static readonly ILog Log = LogManager.GetLogger(nameof(TrafficSettings));

        public void OnLoad(UpdateSystem updateSystem)
        {
            updateSystem.UpdateAt<JunctionSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateBefore<ConnectionSystem, Game.Net.LaneReferencesSystem>(SystemUpdatePhase.Modification4B);
            updateSystem.UpdateBefore<ArrowSystem, Game.Objects.SecondaryObjectSystem>(SystemUpdatePhase.Modification4B);
            Log.Info("Traffic Settings 0.6.0 carregado.");
        }

        public void OnDispose()
        {
            Log.Info("Traffic Settings descarregado.");
        }
    }
}
