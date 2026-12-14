using UnityEngine;

namespace PlaytestAI.Session
{
    /// <summary>
    /// The bot prefabs, as an asset in Resources/ so that a session can be created in any scene
    /// (<see cref="PlaytestBootstrap"/>). Written by ArenaBuilder.Build together with the prefabs.
    /// </summary>
    public class PlaytestPrefabs : ScriptableObject
    {
        public const string ResourceName = "PlaytestPrefabs";

        public GameObject randomBot;
        public GameObject explorerBot;
        public GameObject npc;
    }
}
