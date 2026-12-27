using UnityEngine;
using Unity.MLAgents;
using System.Collections.Generic;

public class PadelEnvironmentManager : MonoBehaviour, IPadelReferee
{
    private SimpleMultiAgentGroup _homeTeamGroup;
    private SimpleMultiAgentGroup _awayTeamGroup;

    [SerializeField] private BallPhysics _ball;

    [Header("Serve")]
    [SerializeField] private float _serveTimeLimit = 7f;    // seconds the server has before it counts as a fault (court sizes: Court.cs)

    [Header("Rewards")]
    [SerializeField] private float _pointReward = 3f;       // the point result: bigger than any single shot (+0.5 touch +1.5 landing)
    [Tooltip("Tick for MA-POCA (point result as team reward), untick for PPO/SAC (as each player's own reward). Never both. " +
             "During training, use_group_rewards in the config yaml overrides this.")]
    [SerializeField] private bool _useGroupRewards = true;

    [Header("Debug")]
    [SerializeField] private bool _verboseLogs = true;      // untick for training: 9 courts flood the Console and slow it down

    [Tooltip("Assign the 4 PadelPlayer agents in the inspector, or let the script find them.")]
    public List<PadelPlayer> players = new List<PadelPlayer>();

    public PadelPlayer Server { get; private set; }         // who serves the current point

    private int _homeBounces = 0;
    private int _awayBounces = 0;
    private int _pointNumber;
    private float _serveTimer;
    private bool _checkServe;                               // the next ball event decides if the serve is in
    private int _serveAttempt;                              // 1 = first serve, 2 = second serve

    // Per-point counters for the training stats (TensorBoard → "Padel" section)
    private int _hitsThisPoint;
    private int _collisionsThisPoint;
    private float _pointTime;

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
        _pointTime += Time.fixedDeltaTime;

        // The ball is waiting for the serve: if the server takes too long, it's a fault
        if (_ball.LastHitterTeam == null && (_serveTimer += Time.fixedDeltaTime) > _serveTimeLimit)
        {
            Stat("ServeInRate", 0f);
            ServeFault(timeout: true);
        }
    }

    // ---- Training stats and logging, used by the players too ----
    private static void Stat(string name, float value) => Academy.Instance.StatsRecorder.Add("Padel/" + name, value);
    private static Team Other(Team t) => t == Team.Home ? Team.Away : Team.Home;
    public void RecordHit(PadelPlayer hitter, bool perfect)
    {
        _hitsThisPoint++;
        Stat("PerfectShotRate", perfect ? 1f : 0f);

        // A new shot: only bounces since the last hit count (fixes "double bounce" across a rally)
        _homeBounces = 0;
        _awayBounces = 0;

        // A second hit before the serve bounced = the receivers volleyed the serve: not allowed, serving team wins
        if (_checkServe && _hitsThisPoint > 1)
        {
            Log($"SERVE VOLLEYED by {hitter.name}");
            hitter.AddReward(-1f); // like a serve fault: an illegal volley must cost more than letting the serve bounce
            EndPoint(Server.team, "ServeVolley");
        }
    }
    public void RecordCollision() => _collisionsThisPoint++;
    public void Log(string message) { if (_verboseLogs) Debug.Log(message); }

    // IPadelReferee: in the full game PadelPlayer judges its own landings, and the others are the real players
    public bool JudgesLandings => false;
    public IEnumerable<OtherPlayer> OthersOf(PadelPlayer me)
    {
        foreach (var p in players)
            if (p != me) yield return new OtherPlayer(p.team, p.transform.localPosition);
    }

    private void HandleBallEvent(BallEvent evt, Vector3 pos)
    {
        if (_ball.LastHitterTeam == null || evt == BallEvent.Stopped) return; // leftover events from the last point

        // The serve's first contact must be a bounce in the diagonal service box
        if (_checkServe)
        {
            _checkServe = false;
            Vector3 s = Server.ServeSpot;
            const float ballRadius = 0.1f, lineHalfWidth = 0.025f;  // lines are 5 cm wide; a ball touching a line is in
            bool inBox = evt == BallEvent.FloorBounce
                && Mathf.Sign(pos.z) != Mathf.Sign(s.z)                                         // other side of the net
                && Mathf.Abs(pos.z) - ballRadius <= Court.ServiceLine + lineHalfWidth           // up to and including the service line
                && pos.x * Mathf.Sign(s.x) <= ballRadius + lineHalfWidth;                       // diagonal half, centre line included
            Stat("ServeInRate", inBox ? 1f : 0f);
            Stat(_serveAttempt == 1 ? "FirstServeIn" : "SecondServeIn", inBox ? 1f : 0f);
            if (!inBox)
            {
                // Centre of the diagonal service box: the closer the first bounce, the smaller the penalty
                float cx = -Mathf.Sign(s.x) * Court.HalfWidth * 0.5f;
                float cz = -Mathf.Sign(s.z) * Court.ServiceLine * 0.5f;
                float miss = Vector2.Distance(new Vector2(pos.x, pos.z), new Vector2(cx, cz));
                Server.AddReward(-0.5f * Mathf.Clamp01(miss / 6f));
                ServeFault();
                return;
            }
            Server.AddReward(1.5f); // same as a good landing, but only inside the service box
            Log($"SERVE IN by {Server.name}");
        }

        // After a shot the ball must bounce on the opponent's floor before touching their walls.
        // Hitting the opponent's wall first = the hitter loses. Playing off your own wall stays legal.
        if (evt == BallEvent.WallBounce)
        {
            Team hitter = _ball.LastHitterTeam.Value;
            bool opponentsWall = hitter == Team.Home ? pos.z < 0f : pos.z > 0f;
            int opponentBounces = hitter == Team.Home ? _awayBounces : _homeBounces;
            if (opponentsWall && opponentBounces == 0)
            {
                EndPoint(Other(hitter), "WallFirst");
                return;
            }
        }

        // Check which side of the net the event happened on
        bool isHomeSide = pos.z > 0f;

        if (evt == BallEvent.FloorBounce)
        {
            if (isHomeSide) _homeBounces++;
            else _awayBounces++;

            // Double Bounce = Point Loss
            if (_homeBounces >= 2) EndPoint(Team.Away, "DoubleBounce");
            else if (_awayBounces >= 2) EndPoint(Team.Home, "DoubleBounce");
        }
        else if (evt == BallEvent.Out)
        {
            // Out AFTER bouncing on the opponent's floor = they couldn't return it: the hitter wins.
            // Out WITHOUT that bounce = the hitter's mistake.
            Team hitter = _ball.LastHitterTeam.Value;
            int opponentBounces = hitter == Team.Home ? _awayBounces : _homeBounces;
            if (opponentBounces > 0) EndPoint(hitter, "Winner");
            else EndPoint(Other(hitter), "Out");
        }
    }

    private void ServeFault(bool timeout = false)
    {
        // A real fault on the first serve: small penalty, second serve, the point goes on.
        // Running out of time is never given a second serve (it would only double the wasted time).
        if (_serveAttempt == 1 && !timeout)
        {
            Log($"FIRST SERVE FAULT by {Server.name}");
            Server.AddReward(-0.2f);
            _serveAttempt = 2;
            PlaceBallForServe();
            Server.ReturnToServeSpot();     // after the ball, so the server's distance memory uses the new ball spot
            return;
        }

        Log($"{(timeout ? "SERVE TIMEOUT" : "DOUBLE FAULT")} by {Server.name}");
        Server.AddReward(timeout ? -3f : -1f);
        EndPoint(Other(Server.team), timeout ? "Timeout" : "Fault");
    }

    private void EndPoint(Team winningTeam, string reason)
    {
        // Point stats: how it ended, how long it was, how many hits and wall/net collisions
        foreach (var r in new[] { "Fault", "Timeout", "DoubleBounce", "Out", "ServeVolley", "WallFirst", "Winner" }) Stat("PointEnd/" + r, r == reason ? 1f : 0f);
        Stat("HitsPerPoint", _hitsThisPoint);
        Stat("PointLength", _pointTime);
        Stat("CollisionsPerPoint", _collisionsThisPoint);

        // The point result, given once: as a team reward for MA-POCA, or as each player's own reward for PPO
        float home = winningTeam == Team.Home ? _pointReward : -_pointReward;
        bool useGroupRewards = Academy.Instance.EnvironmentParameters.GetWithDefault("use_group_rewards", _useGroupRewards ? 1f : 0f) > 0.5f;
        if (useGroupRewards)
        {
            _homeTeamGroup.AddGroupReward(home);
            _awayTeamGroup.AddGroupReward(-home);
        }
        else
        {
            foreach (var p in players) p.AddReward(p.team == Team.Home ? home : -home);
        }

        ResetCourt(); // pick the next server first, so the players' OnEpisodeBegin puts them in place

        _homeTeamGroup.EndGroupEpisode();
        _awayTeamGroup.EndGroupEpisode();
    }

    private void ResetCourt()
    {
        _homeBounces = 0;
        _awayBounces = 0;
        _hitsThisPoint = 0;
        _collisionsThisPoint = 0;
        _pointTime = 0f;

        // Rotate the server: serving team changes every 2 points, the serving player of that team every 4
        // (each player serves from its own half, so the serving side changes with the player)
        _pointNumber++;

        int N = _pointNumber - 1 ;

        Team serveTeam = N / 2 % 2 == 0 ? Team.Home : Team.Away;

        bool isPlayerTwoServing = N / 4 % 2 != 0;

        Server = players.Find(p => p.team == serveTeam && p.ZoneIsLeft == isPlayerTwoServing);

        _serveAttempt = 1;
        PlaceBallForServe();
    }

    // Ball beside the server's serve spot (waist high, a little towards the net); the serve check starts fresh
    private void PlaceBallForServe()
    {
        Vector3 s = Server.ServeSpot;
        _ball.PlaceAt(s + new Vector3(0f, 0.6f, -Mathf.Sign(s.z) * 0.6f));
        _serveTimer = 0f;
        _checkServe = true;
        _hitsThisPoint = 0;              // the volley rule counts hits since the serve
        _homeBounces = _awayBounces = 0;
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
