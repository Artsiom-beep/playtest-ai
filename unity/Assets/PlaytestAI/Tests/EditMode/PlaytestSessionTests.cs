using NUnit.Framework;
using PlaytestAI.Session;
using UnityEngine;

namespace PlaytestAI.Tests
{
    public class PlaytestSessionTests
    {
        [Test]
        public void RandomSpawnPoint_StaysNearARealSpawnPoint()
        {
            // Regression: the first version picked SpawnPoint(Random.Range(0, 1024)) and put
            // training agents up to 300 m outside the arena.
            var go = new GameObject("Session");
            var points = new Transform[4];
            for (var i = 0; i < 4; i++)
            {
                points[i] = new GameObject($"Spawn_{i}").transform;
                points[i].position = new Vector3(i * 3f, 1f, 0f);
            }
            var session = go.AddComponent<PlaytestSession>();
            session.spawnPoints = points;
            try
            {
                for (var k = 0; k < 200; k++)
                {
                    var p = session.RandomSpawnPoint();
                    var nearest = float.MaxValue;
                    foreach (var t in points) nearest = Mathf.Min(nearest, Vector3.Distance(p, t.position));
                    Assert.That(nearest, Is.LessThanOrEqualTo(1.5f), $"spawn {p} is far from every spawn point");
                }
            }
            finally
            {
                Object.DestroyImmediate(go);
                foreach (var t in points) Object.DestroyImmediate(t.gameObject);
            }
        }
    }
}
