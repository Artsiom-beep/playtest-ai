using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// What a character can do in this scene beyond walking and jumping. A game declares its
    /// action set here so bots press the same buttons a player has: dash (BotMotor.Dash) and
    /// interact (levers, keys, doors: Mechanics.Interactable). Scenes without it (the arena)
    /// keep plain walking bots, so their benchmarks stay comparable.
    /// </summary>
    public class PlaytestActions : MonoBehaviour
    {
        public bool dash = true;
        public bool interact = true;
    }
}
