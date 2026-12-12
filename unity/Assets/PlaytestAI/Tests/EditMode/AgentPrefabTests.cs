using NUnit.Framework;
using PlaytestAI.Bots;
using PlaytestAI.Editor;
using PlaytestAI.Npc;
using Unity.MLAgents;
using Unity.MLAgents.Policies;
using UnityEditor;
using UnityEngine;

namespace PlaytestAI.Tests
{
    /// <summary>Checks the agent prefabs ArenaBuilder.Build() saves (run Build first).</summary>
    public class AgentPrefabTests
    {
        [TestCase("ExplorerBot", typeof(ExplorerAgent), ExplorerAgent.BehaviorName, ExplorerAgent.ObservationSize)]
        [TestCase("NpcCompanion", typeof(NpcAgent), NpcAgent.BehaviorName, NpcAgent.ObservationSize)]
        public void Prefab_HasExactlyOneAgentOfTheRightType(string prefab, System.Type agentType, string behavior, int obs)
        {
            // Regression: DecisionRequester added before the Agent made Unity add a second, empty
            // base Agent, which the requester then drove (first training run learned nothing).
            var go = AssetDatabase.LoadAssetAtPath<GameObject>($"{ArenaBuilder.PrefabDir}/{prefab}.prefab");
            Assert.IsNotNull(go, $"{prefab} prefab missing: run PlaytestAI > Build Test Arena");
            var agents = go.GetComponents<Agent>();
            Assert.AreEqual(1, agents.Length, "number of Agent components");
            Assert.AreEqual(agentType, agents[0].GetType());
            var bp = go.GetComponent<BehaviorParameters>();
            Assert.AreEqual(behavior, bp.BehaviorName);
            Assert.AreEqual(obs, bp.BrainParameters.VectorObservationSize);
        }
    }
}
