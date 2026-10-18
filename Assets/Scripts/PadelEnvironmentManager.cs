using UnityEngine;
using Unity.MLAgents;
using System.Collections.Generic;

public class PadelEnvironmentManager : MonoBehaviour
{
    private SimpleMultiAgentGroup _homeTeamGroup;
    private SimpleMultiAgentGroup _awayTeamGroup;

    [SerializeField] private BallPhysics _ball;

    [Header("Ball Feed (start of every point)")]
    [SerializeField] private Vector3 _feedPosition = new Vector3(-2.5f, 3f, 5f); // where the ball starts (Home side)
    [SerializeField] private float _feedArcHeight = 2.5f;                       // apex above the floor
    [SerializeField] private Vector2 _feedTargetX = new Vector2(-4f, 4f);       // random landing range on the Away side
    [SerializeField] private Vector2 _feedTargetZ = new Vector2(-8f, -2f);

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

        ResetCourt(); // first point starts with a feed too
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

        // Throw the ball over the net from the same spot every point, so the Away team has to react
        _ball.PlaceAt(_feedPosition);
        float targetX = Random.Range(_feedTargetX.x, _feedTargetX.y);
        float targetZ = Random.Range(_feedTargetZ.x, _feedTargetZ.y);
        Vector3 feedVelocity = _ball.VelocityToLandAt(_feedPosition, targetX, targetZ, _feedArcHeight);
        _ball.Launch(feedVelocity, Team.Home);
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