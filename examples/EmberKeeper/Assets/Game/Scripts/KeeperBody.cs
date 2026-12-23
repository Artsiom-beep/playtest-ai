using PlaytestAI.Movement;
using UnityEngine;

namespace EmberKeeper
{
    /// <summary>Lets PlaytestAI's bots play the real keeper (docs/your-own-game.md). Does nothing
    /// in normal play.</summary>
    public class KeeperBody : PlayerBody
    {
        PlayerInput _input;

        void Awake() => _input = GetComponent<PlayerInput>();

        protected override void OnBecomeBot() => _input.remote = true;

        protected override void Drive(Vector3 direction, bool jump)
        {
            _input.move = new Vector2(direction.x, direction.z);
            if (jump) _input.Jump();
        }
    }
}
