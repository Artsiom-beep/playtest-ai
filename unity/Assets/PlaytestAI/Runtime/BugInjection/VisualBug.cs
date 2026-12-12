using System.Collections.Generic;
using UnityEngine;

namespace PlaytestAI.BugInjection
{
    /// <summary>
    /// A planted visual bug: something that looks wrong but plays fine. Lives on the same marker
    /// object as its <see cref="PlantedBug"/>. <see cref="zone"/> is the world box where the bug is
    /// drawn: a screenshot pixel whose 3D point (camera ray hit) lies inside it shows the bug.
    /// That is how screenshots get ground-truth labels (training and evaluation only).
    /// Built by <see cref="VisualBugFactory"/>.
    /// </summary>
    public class VisualBug : MonoBehaviour
    {
        public PlantedBugKind kind;
        public Bounds zone;
        [Tooltip("Floor tile whose renderer was replaced by pieces (render hole / stretched patch).")]
        public Renderer hiddenRenderer;
        [Tooltip("Objects created for this bug; removed with it.")]
        public List<GameObject> created = new List<GameObject>();

        public bool Shows(Vector3 worldPoint) => zone.Contains(worldPoint);

        /// <summary>
        /// Puts the level back as if the bug was never planted. Deactivates first, because Destroy
        /// only happens at the end of the frame and the telemetry recorder lists planted bugs and
        /// visible renderers right after this in the same frame.
        /// </summary>
        public void Remove()
        {
            if (hiddenRenderer != null) hiddenRenderer.enabled = true;
            foreach (var go in created)
                if (go != null) Kill(go);
            Kill(gameObject);
        }

        static void Kill(GameObject go)
        {
            go.SetActive(false);
            if (Application.isPlaying) Destroy(go);
            else DestroyImmediate(go);
        }
    }
}
