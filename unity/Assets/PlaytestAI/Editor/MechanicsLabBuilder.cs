using PlaytestAI.BugInjection;
using PlaytestAI.Mechanics;
using PlaytestAI.Session;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using static PlaytestAI.Editor.ArenaBuilder;

namespace PlaytestAI.Editor
{
    /// <summary>
    /// A level with game mechanics: three rooms in a row, joined by an open archway, a lever
    /// door and a locked door in each inner wall; keys to pick up; dash (PlaytestActions); glass
    /// panes and thin walls. Three mechanics bugs are planted, each the way such bugs look in
    /// real code:
    ///   broken_trigger     Door_B opens once and never again (forgets to reset a flag)
    ///   item_not_consumed  LockedDoor_B opens but does not take the key
    ///   wall_clip          the dash's blocker mask misses the glass panes' layer: dash goes through
    /// Door_A, LockedDoor_A and the two Partition walls are the same mechanics without the bug:
    /// findings there would be false positives.
    /// No session or spawn points (PlaytestBootstrap, SpawnFinder). Level is code: rebuild, do
    /// not edit the scene. Menu: PlaytestAI > Build Mechanics Lab.
    /// </summary>
    public static class MechanicsLabBuilder
    {
        public const string ScenePath = Root + "/Scenes/MechanicsLab.unity";
        const float WallHeight = 3f;
        const int TransparentFX = 1; // built-in layer; NOT in BotMotor.dashBlockers (the bug)

        // Ground truth, also used by tests.
        public static readonly Vector3 BrokenDoor = new Vector3(6f, 0f, -4f);
        public static readonly Vector3 KeptKeyDoor = new Vector3(6f, 0f, 4f);
        public static readonly Vector3 Glass = new Vector3(0f, 0f, -4.5f);

        [MenuItem("PlaytestAI/Build Mechanics Lab")]
        public static void Build()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            BuildLevel();
            var cam = Camera.main;
            if (cam != null) cam.transform.SetPositionAndRotation(new Vector3(0f, 30f, -24f), Quaternion.Euler(55f, 0f, 0f));
            EditorSceneManager.SaveScene(scene, ScenePath);
            AddToBuildSettings(ScenePath, first: false);
            Debug.Log($"[PlaytestAI] Mechanics lab built: {ScenePath}");
        }

        public static GameObject BuildLevel()
        {
            var root = new GameObject("MechanicsLab");
            root.AddComponent<PlaytestActions>(); // bots may dash and interact here
            var m = Materials.Load();
            var glass = GlassMaterial();
            var red = Materials.Mat("LeverRed", Shader.Find("Standard"), null, new Color(0.85f, 0.15f, 0.1f), 1f, Vector2.one);
            var gold = Materials.Mat("KeyGold", Shader.Find("Standard"), null, new Color(1f, 0.8f, 0.1f), 1f, Vector2.one);
            var steel = Materials.Mat("DoorSteel", Shader.Find("Standard"), null, new Color(0.45f, 0.5f, 0.58f), 1f, Vector2.one);
            var locked = Materials.Mat("DoorLocked", Shader.Find("Standard"), null, new Color(0.55f, 0.35f, 0.15f), 1f, Vector2.one);

            // Floor 40 x 16 m (top at y = 0) and 3 m outer walls.
            var floor = Child(root, "Floor");
            for (var ix = 0; ix < 5; ix++)
            for (var iz = 0; iz < 2; iz++)
                Paint(Box(floor, $"Floor_{ix}_{iz}", new Vector3(-16f + 8f * ix, -0.5f, -4f + 8f * iz), new Vector3(8f, 1f, 8f)), m.Floor);
            var walls = Child(root, "Walls");
            Paint(Box(walls, "Wall_N", new Vector3(0f, 1.5f, 8.5f), new Vector3(42f, WallHeight, 1f)), m.Wall);
            Paint(Box(walls, "Wall_S", new Vector3(0f, 1.5f, -8.5f), new Vector3(42f, WallHeight, 1f)), m.Wall);
            Paint(Box(walls, "Wall_E", new Vector3(20.5f, 1.5f, 0f), new Vector3(1f, WallHeight, 16f)), m.Wall);
            Paint(Box(walls, "Wall_W", new Vector3(-20.5f, 1.5f, 0f), new Vector3(1f, WallHeight, 16f)), m.Wall);

            // Inner walls at x = -6 (A) and x = 6 (B): openings at z -5..-3 (lever door),
            // -1..1 (archway, always open) and 3..5 (locked door).
            foreach (var (x, tag) in new[] { (-6f, "A"), (6f, "B") })
            {
                foreach (var (z0, z1) in new[] { (-8f, -5f), (-3f, -1f), (1f, 3f), (5f, 8f) })
                    Paint(Box(walls, $"Inner_{tag}_{z0}_{z1}", new Vector3(x, 1.5f, (z0 + z1) / 2f), new Vector3(0.5f, WallHeight, z1 - z0)), m.Wall);

                var leverDoor = DoorBox(root, $"Door_{tag}", new Vector3(x, 1.5f, -4f), steel);
                foreach (var dx in new[] { -2f, 2f })
                {
                    var lever = Paint(Box(root, $"Lever_{tag}{(dx < 0 ? 1 : 2)}", new Vector3(x + dx, 0.6f, -6.2f), new Vector3(0.3f, 1.2f, 0.3f)), red);
                    lever.isStatic = false;
                    lever.AddComponent<Lever>().door = leverDoor;
                }
                var lockedDoor = DoorBox(root, $"LockedDoor_{tag}", new Vector3(x, 1.5f, 4f), locked)
                    .gameObject.AddComponent<LockedDoor>();

                if (tag == "B") // the two planted mechanics bugs are in room B's wall
                {
                    leverDoor.resetsAfterClose = false;
                    lockedDoor.consumesKey = false;
                }
            }

            // Keys, one per room, near the locked doors.
            foreach (var (x, i) in new[] { (-13f, 1), (0f, 2), (13f, 3) })
            {
                var key = Paint(Box(root, $"Key_{i}", new Vector3(x, 0.5f, 6f), new Vector3(0.4f, 0.4f, 0.4f)), gold);
                key.isStatic = false;
                Object.DestroyImmediate(key.GetComponent<Collider>()); // walk-through pickup
                key.AddComponent<KeyPickup>();
            }

            // A glass pane in the middle room (layer TransparentFX: the dash ignores it, the bug)
            // and an ordinary thin wall of the same size in each outer room (dash stops there).
            var pane = Paint(Box(root, "GlassPane", Glass + new Vector3(0f, 1.5f, 0f), new Vector3(5f, WallHeight, 0.2f)), glass);
            pane.layer = TransparentFX;
            Paint(Box(root, "Partition_A", new Vector3(-13f, 1.5f, -3f), new Vector3(5f, WallHeight, 0.2f)), m.Wall);
            Paint(Box(root, "Partition_B", new Vector3(13f, 1.5f, -3f), new Vector3(5f, WallHeight, 0.2f)), m.Wall);

            var bugs = Child(root, "PlantedBugs");
            Plant(bugs, "door_b_works_once", PlantedBugKind.BrokenTrigger, BrokenDoor, 3f);
            Plant(bugs, "locked_door_b_keeps_key", PlantedBugKind.ItemNotConsumed, KeptKeyDoor, 3f);
            Plant(bugs, "dash_through_glass", PlantedBugKind.WallClip, Glass, 3f);
            return root;
        }

        static Door DoorBox(GameObject parent, string name, Vector3 centre, Material mat)
        {
            var go = Paint(Box(parent, name, centre, new Vector3(0.4f, WallHeight, 2f)), mat);
            go.isStatic = false; // it moves
            return go.AddComponent<Door>();
        }

        static void Plant(GameObject parent, string id, PlantedBugKind kind, Vector3 position, float radius)
        {
            var go = Child(parent, id);
            go.transform.position = position;
            var bug = go.AddComponent<PlantedBug>();
            bug.bugId = id;
            bug.kind = kind;
            bug.radius = radius;
        }

        static GameObject Paint(GameObject go, Material mat)
        {
            go.GetComponent<Renderer>().sharedMaterial = mat;
            return go;
        }

        static Material GlassMaterial()
        {
            var mat = Materials.Mat("Glass", Shader.Find("Standard"), null, new Color(0.6f, 0.85f, 1f, 0.35f), 1f, Vector2.one);
            // Standard shader in Fade mode: see-through, still drawn (it is a visible wall).
            mat.SetFloat("_Mode", 2f);
            mat.SetOverrideTag("RenderType", "Transparent");
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.EnableKeyword("_ALPHABLEND_ON");
            mat.renderQueue = 3000;
            EditorUtility.SetDirty(mat);
            return mat;
        }
    }
}
