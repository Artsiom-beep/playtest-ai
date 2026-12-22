using UnityEngine;

namespace EmberKeeper
{
    /// <summary>Score line and the win message.</summary>
    public class Hud : MonoBehaviour
    {
        public Keeper player;
        public Brazier[] braziers;
        float _wonAt = -1f;

        void Update()
        {
            foreach (var b in braziers) if (!b.Lit) return;
            if (_wonAt < 0f) _wonAt = Time.timeSinceLevelLoad;
        }

        void OnGUI()
        {
            var style = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold };
            var lit = 0;
            foreach (var b in braziers) if (b.Lit) lit++;
            GUI.Label(new Rect(16, 10, 900, 32), $"Health {player.health}    Embers {player.embers}/{Keeper.MaxEmbers}    Braziers {lit}/{braziers.Length}", style);
            GUI.Label(new Rect(16, 40, 900, 32), _wonAt >= 0f ? $"All braziers burn! Time: {_wonAt:0.0} s" : "Carry embers to the braziers. Light all four at once.", style);
        }
    }
}
