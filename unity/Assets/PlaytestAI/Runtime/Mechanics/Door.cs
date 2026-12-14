using PlaytestAI.Telemetry;
using UnityEngine;

namespace PlaytestAI.Mechanics
{
    /// <summary>
    /// A door that lifts up when opened and comes down after <see cref="openSeconds"/>. Opened by
    /// a <see cref="Lever"/> or a <see cref="LockedDoor"/>. Reports door_opened / door_closed when
    /// it physically moves, so rules see what the door did, not what the code meant to do.
    /// </summary>
    public class Door : MonoBehaviour, IDynamicPart
    {
        public float openSeconds = 4f;
        public float liftHeight = 3.2f;

        [Tooltip("False = PLANTED BUG (broken_trigger): the door forgets to clear its 'open' flag " +
                 "when it closes, so it opens once and never again; every later Open() only " +
                 "extends a timer of a door that is already down.")]
        public bool resetsAfterClose = true;

        bool _isOpen;   // logic: an open was requested and the door has not reset yet
        bool _raised;   // physics: the door is up and can be walked under
        float _closeAt;
        Vector3 _closedPosition;
        bool _initialised;

        public bool IsRaised => _raised;

        void Awake() => Init();

        void Init()
        {
            if (_initialised) return;
            _closedPosition = transform.position;
            _initialised = true;
        }

        public void Open(GameObject actor)
        {
            Init();
            _closeAt = Time.time + openSeconds;
            if (_isOpen) return; // already open: stays open longer
            _isOpen = true;
            _raised = true;
            transform.position = _closedPosition + Vector3.up * liftHeight;
            PlaytestEvents.Log(actor, "door_opened", name);
        }

        void FixedUpdate()
        {
            if (_raised && Time.time >= _closeAt) Close();
        }

        /// <summary>Comes down now (the timer calls it; tests call it directly).</summary>
        public void Close()
        {
            Init();
            if (!_raised) return;
            _raised = false;
            transform.position = _closedPosition;
            if (resetsAfterClose) _isOpen = false;
            PlaytestEvents.Log(null, "door_closed", name);
        }
    }
}
