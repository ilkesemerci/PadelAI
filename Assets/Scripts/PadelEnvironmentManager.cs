using UnityEngine;
using Unity.MLAgents;
using System.Collections.Generic;

public class PadelEnvironmentManager : MonoBehaviour
{
    private SimpleMultiAgentGroup _homeTeamGroup;
    private SimpleMultiAgentGroup _awayTeamGroup;

    [Tooltip("Assign the 4 PadelPlayer agents in the inspector, or let the script find them.")]
    public List<PadelPlayer> players = new List<PadelPlayer>();

    void Start()
    {
        // Two groups for two teams
        _homeTeamGroup = new SimpleMultiAgentGroup();
        _awayTeamGroup = new SimpleMultiAgentGroup();

        // Find agents in the scene
        if (players.Count == 0)
        {
            players = new List<PadelPlayer>(GetComponentsInChildren<PadelPlayer>());
        }

        // Register agents to their groups by looking at their teams
        foreach (var player in players)
        {
            if (player.team == Team.Home)
            {
                _homeTeamGroup.RegisterAgent(player);
            }
            else if (player.team == Team.Away)
            {
                _awayTeamGroup.RegisterAgent(player);
            }
        }
        
        Debug.Log("Agents successfully registered to their MultiAgentGroups.");
    }

    // Helper methods to manage rewards for the whole team from other scripts
    public void AddTeamReward(Team team, float reward)
    {
        if (team == Team.Home) _homeTeamGroup.AddGroupReward(reward);
        else _awayTeamGroup.AddGroupReward(reward);
    }

    public void EndTeamEpisode(Team team)
    {
        if (team == Team.Home) _homeTeamGroup.EndGroupEpisode();
        else _awayTeamGroup.EndGroupEpisode();
    }
}