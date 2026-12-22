using UnityEngine;

namespace EmberKeeper
{
    /// <summary>A raft crossing the lava, back and forth.</summary>
    public class Ferry : MonoBehaviour
    {
        public float reach = 1.4f, period = 6f;
        Rigidbody _body;
        Vector3 _home;

        void Start()
        {
            _body = GetComponent<Rigidbody>();
            _home = transform.position;
        }

        void FixedUpdate() =>
            _body.MovePosition(_home + Vector3.right * (reach * Mathf.Sin(Time.time * 2f * Mathf.PI / period)));
    }
}
