using PlaytestAI.Movement;
using UnityEngine;

namespace PlaytestAI.BugInjection
{
    /// <summary>
    /// Planted "physics_spike" bug: a jump pad with a designer typo in its force (25 instead of 2.5).
    /// Bots that touch it get launched across the map, which the anomaly detector should notice.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class BuggyJumpPad : MonoBehaviour
    {
        public float upwardVelocity = 25f;

        void Reset() => GetComponent<Collider>().isTrigger = true;

        void OnTriggerEnter(Collider other)
        {
            var rb = other.attachedRigidbody;
            if (rb == null) return;
            rb.AddForce(Vector3.up * upwardVelocity + Random.insideUnitSphere * 5f, ForceMode.VelocityChange);
            var motor = rb.GetComponent<BotMotor>();
            if (motor != null) motor.Log("launched");
        }
    }
}
