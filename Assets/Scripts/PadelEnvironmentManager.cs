using UnityEngine;
using Unity.MLAgents;
using System.Collections.Generic;

public class PadelEnvironmentManager : MonoBehaviour
{
    private SimpleMultiAgentGroup _homeTeamGroup;
    private SimpleMultiAgentGroup _awayTeamGroup;

    [SerializeField] private BallPhysics _ball;

    [Tooltip("Assign the 4 PadelPlayer agents in the inspector, or let the script find them.")]
    public List<PadelPlayer> players = new List<PadelPlayer>();

    private int _homeBounces = 0;
    private int _awayBounces = 0;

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

        _ball.OnBallEvent += HandleBallEvent;
    }

    private void HandleBallEvent(BallEvent evt, Vector3 pos)
    {
        // Check which side of the net the event happened on
        bool isHomeSide = pos.z > 0f; 

        if (evt == BallEvent.FloorBounce)
        {
            if (isHomeSide) _homeBounces++;
            else _awayBounces++;

            // Double Bounce = Point Loss
            if (_homeBounces >= 2) EndPoint(Team.Away); 
            else if (_awayBounces >= 2) EndPoint(Team.Home);
        }
        else if (evt == BallEvent.Out)
        {
            // If it goes out, the team that last hit it loses the point
            if (_ball.LastHitterTeam == Team.Home) EndPoint(Team.Away);
            else EndPoint(Team.Home);
        }
    }

    private void EndPoint(Team winningTeam)
    {
        if (winningTeam == Team.Home)
        {
            _homeTeamGroup.AddGroupReward(1f);
            _awayTeamGroup.AddGroupReward(-1f);
        }
        else
        {
            _homeTeamGroup.AddGroupReward(-1f);
            _awayTeamGroup.AddGroupReward(1f);
        }

        _homeTeamGroup.EndGroupEpisode();
        _awayTeamGroup.EndGroupEpisode();
        
        ResetCourt();
    }

    private void ResetCourt()
    {
        _homeBounces = 0;
        _awayBounces = 0;

        _ball.PlaceAt(new Vector3(-2.5f, 3f, 5f)); 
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