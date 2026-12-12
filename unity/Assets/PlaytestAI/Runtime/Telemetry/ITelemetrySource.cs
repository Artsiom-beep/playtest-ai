using UnityEngine;

namespace PlaytestAI.Telemetry
{
    /// <summary>Anything the recorder samples every tick (bots, NPCs, the player).</summary>
    public interface ITelemetrySource
    {
        string BotId { get; }
        Vector3 Position { get; }
        Vector3 Velocity { get; }
        bool Grounded { get; }
        /// <summary>(move_x, move_z, jump) intent of the controller this tick.</summary>
        Vector3 Input { get; }
    }
}
