using UnityEngine;
using Unity.MLAgents;
using System.Collections.Generic;

public class PadelEnvironmentManager : MonoBehaviour
{
    private SimpleMultiAgentGroup _homeTeamGroup;
    private SimpleMultiAgentGroup _awayTeamGroup;

    [SerializeField] private BallPhysics _ball;

    [Header("Serve")]
    [SerializeField] private float _serviceLineZ = 6.2f;   // service boxes run from the net to this line
    [SerializeField] private float _serveTimeLimit = 7f;    // seconds the server has before it counts as a fault

    [Tooltip("Assign the 4 PadelPlayer agents in the inspector, or let the script find them.")]
    public List<PadelPlayer> players = new List<PadelPlayer>();

    public PadelPlayer Server { get; private set; }         // who serves the current point

    private int _homeBounces = 0;
    private int _awayBounces = 0;
    private int _pointNumber;
    private float _serveTimer;
    private bool _checkServe;                               // the next ball event decides if the serve is in

    void Start()
    {
        // Two groups for two teams
        _homeTeamGroup = new SimpleMultiAgentGroup();
        _awayTeamGroup = new SimpleMultiAgentGroup();

        // Find agents in the scene (they sit under Team One / Team Two, siblings of this object)
        if (players.Count == 0)
        {
            players = new List<PadelPlayer>(transform.parent.GetComponentsInChildren<PadelPlayer>());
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

        ResetCourt(); // set up the first serve
    }

    void FixedUpdate()
    {
        // The ball is waiting for the serve: if the server takes too long, it's a fault.
        // The extra -1 makes stalling worse than any real serve attempt, so the server always tries.
        if (_ball.LastHitterTeam == null && (_serveTimer += Time.fixedDeltaTime) > _serveTimeLimit)
        {
            ServeFault();
        }
    }

    private void HandleBallEvent(BallEvent evt, Vector3 pos)
    {
        if (_ball.LastHitterTeam == null || evt == BallEvent.Stopped) return; // leftover events from the last point

        // The serve's first contact must be a bounce in the diagonal service box
        if (_checkServe)
        {
            _checkServe = false;
            Vector3 s = Server.ServeSpot;
            bool inBox = evt == BallEvent.FloorBounce
                && Mathf.Sign(pos.z) != Mathf.Sign(s.z) && Mathf.Abs(pos.z) < _serviceLineZ  // other side, before the service line
                && Mathf.Sign(pos.x) != Mathf.Sign(s.x);                                     // diagonal half
            if (!inBox) { ServeFault(); return; }
            Debug.Log($"SERVE IN by {Server.name}");
        }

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

    private void ServeFault()
    {
        Debug.Log($"SERVE FAULT by {Server.name}");
        Server.AddReward(-1f);
        EndPoint(Server.team == Team.Home ? Team.Away : Team.Home);
    }

    private void EndPoint(Team winningTeam)
    {
        // Every player gets the point result as its own reward (PPO ignores group rewards)
        foreach (var p in players) p.AddReward(p.team == winningTeam ? 1f : -1f);

        // Group rewards are kept for a possible switch to MA-POCA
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

        ResetCourt(); // pick the next server first, so the players' OnEpisodeBegin puts them in place

        _homeTeamGroup.EndGroupEpisode();
        _awayTeamGroup.EndGroupEpisode();
    }

    private void ResetCourt()
    {
        _homeBounces = 0;
        _awayBounces = 0;

        // Rotate the server: side changes every point, serving team every 2 points
        _pointNumber++;

        int N = _pointNumber - 1 ;

        Team serveTeam = N / 2 % 2 == 0 ? Team.Home : Team.Away;

        bool isPlayerTwoServing = N / 4 % 2 != 0;
        bool serveFromLeft = _pointNumber % 2 == 0;

        Server = players.Find(p => p.team == serveTeam && p.ZoneIsLeft == isPlayerTwoServing);

        // Hold the ball beside the server: waist high, a little towards the net
        Vector3 s = Server.ServeSpot;
        _ball.PlaceAt(s + new Vector3(0f, 0.6f, -Mathf.Sign(s.z) * 0.6f));
        _serveTimer = 0f;
        _checkServe = true;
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
