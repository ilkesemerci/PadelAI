using System.Collections.Generic;
using UnityEngine;
using Unity.MLAgents;

/// Positioning drill. Two learning teammates (Home, z > 0) only move; the ball is hit automatically by whoever gets
/// within reach first. Two scripted opponents (Away) move, reach and hit with the same limits and can also miss.
/// The rally goes on until one side fails or Home has returned the maximum number of balls. Rewards are always shared.
public class PositioningDrillManager : MonoBehaviour
{
    public enum HomeControl { LearningAgents, StandStill, BothChase, SplitCourt }

    [Header("References")]
    [SerializeField] private BallPhysics _ball;
    [SerializeField] private PositioningAgent[] _home = new PositioningAgent[2];
    [SerializeField] private Transform[] _away = new Transform[2];      // plain objects: no Agent, no collider

    [Header("Drill")]
    [Tooltip("LearningAgents for training and testing models. The others are scripted baselines to compare with.")]
    [SerializeField] private HomeControl _homeControl = HomeControl.LearningAgents;
    [SerializeField] private int _maxReturns = 20;                      // a rally this long ends as a draw
    [SerializeField] private int _awaySmartness = 12;                   // opponents pick the hardest of this many random shots
    [SerializeField] private int _homeSmartness = 4;                    // same for Home's automatic shots
    [SerializeField] private float _startJitter = 1f;                   // random start offset (m)

    [Header("Shared rewards")]
    [Tooltip("Tick for MA-POCA (group reward). Untick for PPO and SAC (the same reward to both players).")]
    [SerializeField] private bool _useGroupRewards = false;
    [SerializeField] private float _returnReward = 0.05f;               // each ball Home gets back
    [SerializeField] private float _pointReward = 1f;                   // + point won, - point lost

    [Header("Evaluation")]
    [SerializeField] private int _logEvery = 500;                       // Debug.Log the totals every N rallies (0 = off)

    private const float PlayerX = 2.5f, PlayerY = 2.9f, ReadyZ = 6f;
    private const int ThinkEvery = 5;                                   // scripted players decide as often as the agents
    private static readonly float[] Apex = { 0f, 1.5f, 3f, 4.5f };      // 0 = flat, straight from the contact height

    // Totals over all courts
    private static int _rallies, _won, _lost, _returned, _missed, _courts, _groupCourts;

    private struct PathPoint { public Vector3 pos; public int bounces; }
    private struct Plan { public int x, z; public Vector3 goal; }
    private readonly List<PathPoint> _path = new List<PathPoint>(500);  // the ball's future since the last hit
    private readonly Plan[] _homePlan = new Plan[2], _awayPlan = new Plan[2];
    private int _step;                                                  // physics steps since the last hit
    private int _think;
    private int _bounces;                                               // floor bounces on the receiving side
    private float _receiver;                                            // side that must return the ball: +1 Home, -1 Away
    private int _homeReturns;
    private float _startTime;
    private bool _ending, _draw;
    private SimpleMultiAgentGroup _group;

    // ---- Used by PositioningAgent ----
    public BallPhysics Ball => _ball;
    public bool AgentsInControl => _homeControl == HomeControl.LearningAgents;
    public bool BallComingToHome => _receiver > 0f;
    public bool BouncedOnHomeSide => _receiver > 0f && _bounces > 0;
    public Vector3 Opponent(int i) => _away[i].localPosition;
    public Vector3 PartnerOf(PositioningAgent me) => (_home[0] == me ? _home[1] : _home[0]).transform.localPosition;
    public Vector3 PredictLanding()
    {
        const float g = 9.81f;
        Vector3 p = _ball.Position, v = _ball.Velocity;
        float drop = Mathf.Max(0f, p.y - (Court.FloorY + 0.1f));
        return p + new Vector3(v.x, 0f, v.z) * ((v.y + Mathf.Sqrt(v.y * v.y + 2f * g * drop)) / g);
    }

    private static void Stat(string name, float value) => Academy.Instance.StatsRecorder.Add("Position/" + name, value);
    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetTotals() => _rallies = _won = _lost = _returned = _missed = _courts = _groupCourts = 0;

    private void Awake()
    {
        _courts++;
        if (_useGroupRewards) _groupCourts++;
    }

    private void Start()
    {
        // The checkbox must be the same on every court, or the algorithms are not trained on the same thing
        if (_groupCourts != 0 && _groupCourts != _courts)
            Debug.LogError($"Use Group Rewards is ticked on {_groupCourts} of {_courts} courts. Make them all the same.");

        _ball.OnBallEvent += OnBallEvent;
        if (_useGroupRewards)
        {
            _group = new SimpleMultiAgentGroup();
            foreach (var agent in _home) _group.RegisterAgent(agent);
        }
        StartRally();
    }

    private void OnDestroy()
    {
        if (_ball != null) _ball.OnBallEvent -= OnBallEvent;
    }

    private void StartRally()
    {
        for (int i = 0; i < 2; i++)
        {
            float x = i == 0 ? PlayerX : -PlayerX;
            _home[i].transform.localPosition = new Vector3(x + Jitter(), PlayerY, ReadyZ + Jitter());
            _away[i].localPosition = new Vector3(x, PlayerY, -ReadyZ);
        }

        // An opponent starts the rally from the back of their court
        Vector3 from = new Vector3(Random.Range(-4f, 4f), 3f, -Random.Range(5f, 9f));
        _away[from.x > 0f ? 0 : 1].localPosition = new Vector3(from.x, PlayerY, from.z);
        _homeReturns = 0;
        _startTime = Time.time;
        _ending = _draw = false;
        _think = 0;
        _ball.PlaceAt(from);
        Hit(Team.Away);
    }

    private float Jitter() => Random.Range(-_startJitter, _startJitter);

    private void FixedUpdate()
    {
        if (_ending) { EndRally(); return; }
        _step++;

        // Whoever reaches the ball first hits it; if both can, the nearest one
        if (_ball.InFlight && _ball.Position.z * _receiver > 0f)
        {
            float d = _receiver > 0f
                ? Mathf.Min(Vector3.Distance(_home[0].transform.localPosition, _ball.Position), Vector3.Distance(_home[1].transform.localPosition, _ball.Position))
                : Mathf.Min(Vector3.Distance(_away[0].localPosition, _ball.Position), Vector3.Distance(_away[1].localPosition, _ball.Position));
            if (d < PlayerModel.HitReach)
            {
                if (_receiver < 0f) Hit(Team.Away);
                else if (HomeReturned()) return;
            }
        }

        bool think = _think++ % ThinkEvery == 0;
        if (think) MakePlans(_awayPlan, _away[0].localPosition, _away[1].localPosition, -1f, HomeControl.SplitCourt);
        for (int i = 0; i < 2; i++) _away[i].localPosition = Follow(_awayPlan[i], _away[i].localPosition, -1f);

        if (_homeControl == HomeControl.BothChase || _homeControl == HomeControl.SplitCourt)
        {
            if (think) MakePlans(_homePlan, _home[0].transform.localPosition, _home[1].transform.localPosition, 1f, _homeControl);
            for (int i = 0; i < 2; i++)
                _home[i].transform.localPosition = Follow(_homePlan[i], _home[i].transform.localPosition, 1f);
        }
    }

    // ---- Hitting ----

    private bool HomeReturned()     // true = the rally is over (maximum reached)
    {
        _returned++;
        _homeReturns++;
        Stat("BallReturned", 1f);
        Reward(_returnReward);

        // What formation were they in when they got the ball back?
        Vector3 a = _home[0].transform.localPosition, b = _home[1].transform.localPosition;
        Stat("PartnerDistance", Flat(a, b));
        Stat("TeamDepth", (a.z + b.z) * 0.5f);                                     // m from the net
        Stat("DepthDifference", Mathf.Abs(a.z - b.z));                             // 0 = side by side
        Stat("BothOnSameSide", (a.x > 0f) == (b.x > 0f) ? 1f : 0f);
        Stat("Volley", _bounces == 0 ? 1f : 0f);

        if (_homeReturns >= _maxReturns) { _draw = true; Finish("Draw"); return true; }
        Hit(Team.Home);
        return false;
    }

    private void Hit(Team hitter)
    {
        _receiver = hitter == Team.Home ? -1f : 1f;
        Vector3 velocity = ChooseShot(_ball.Position, _receiver, hitter == Team.Home ? _homeSmartness : _awaySmartness);
        _ball.Launch(velocity, hitter);
        _bounces = 0;
        _step = 0;
        BuildPath(velocity);
    }

    // Of several random legal shots, take the one that gives the defenders the least time
    private Vector3 ChooseShot(Vector3 from, float side, int smartness)
    {
        Vector3 d0 = side > 0f ? _home[0].transform.localPosition : _away[0].localPosition;
        Vector3 d1 = side > 0f ? _home[1].transform.localPosition : _away[1].localPosition;
        Vector3 best = _ball.VelocityToLandAt(from, 0f, side * 5f, 5.5f);           // safe high ball if nothing else works
        float bestPressure = -1f;
        for (int tries = 0, found = 0; tries < 200 && found < smartness; tries++)
        {
            float x = Random.Range(-4.6f, 4.6f), z = side * Random.Range(2f, 9f);
            Vector3 v = _ball.VelocityToLandAt(from, x, z, Apex[Random.Range(0, Apex.Length)]);
            if (!BallPredictor.LandsOn(from, v, side, Time.fixedDeltaTime)) continue;
            found++;
            float flight = Mathf.Abs(z - from.z) / Mathf.Max(0.01f, Mathf.Abs(v.z));
            float pressure = Mathf.Min(PlayerModel.TravelTime(d0, x, z, side), PlayerModel.TravelTime(d1, x, z, side)) / flight;
            if (pressure > bestPressure) { bestPressure = pressure; best = v; }
        }
        return best;
    }

    // ---- Scripted players ----

    private void BuildPath(Vector3 velocity)
    {
        _path.Clear();
        var ball = new BallPredictor(_ball.Position, velocity);
        int bounces = 0;
        for (int i = 0; i < 500; i++)
        {
            var c = ball.Step(Time.fixedDeltaTime);
            if ((c & BallPredictor.Contact.Floor) != 0 && ball.Position.z * _receiver > 0f) bounces++;
            if (bounces >= 2 || !ball.Flying) return;
            _path.Add(new PathPoint { pos = ball.Position, bounces = bounces });
        }
    }

    // Earliest spot where a player can meet the ball; returns the time, or infinity if it can't
    private float Intercept(Vector3 player, float side, out Vector3 spot)
    {
        spot = player;
        float reach = PlayerModel.HitReach * 0.95f;
        for (int i = _step; i < _path.Count; i++)
        {
            Vector3 b = _path[i].pos;
            float dy = b.y - player.y;
            if (b.z * side <= 0.3f || Mathf.Abs(dy) >= reach) continue;
            float time = (i - _step + 1) * Time.fixedDeltaTime;
            float flatReach = Mathf.Sqrt(reach * reach - dy * dy);
            float d = Flat(b, player);
            if (d <= flatReach) return time;                                       // it comes to me
            Vector3 g = player + new Vector3(b.x - player.x, 0f, b.z - player.z) * ((d - flatReach) / d);
            if (PlayerModel.TravelTime(player, g.x, g.z, side) <= time) { spot = g; return time; }
        }
        return float.PositiveInfinity;
    }

    private void MakePlans(Plan[] plans, Vector3 p0, Vector3 p1, float side, HomeControl style)
    {
        bool ours = _receiver == side;
        plans[0].goal = new Vector3(PlayerX, PlayerY, side * ReadyZ);              // back to the ready spots
        plans[1].goal = new Vector3(-PlayerX, PlayerY, side * ReadyZ);
        if (ours)
        {
            float t0 = Intercept(p0, side, out Vector3 s0), t1 = Intercept(p1, side, out Vector3 s1);
            Vector3 ball = _ball.Position;
            Vector3 chase = new Vector3(ball.x, PlayerY, side * Mathf.Max(ball.z * side, 1f));
            bool c0 = !float.IsInfinity(t0), c1 = !float.IsInfinity(t1);
            if (style == HomeControl.BothChase)                                     // no teamwork: both go for every ball
            {
                plans[0].goal = c0 ? s0 : chase;
                plans[1].goal = c1 ? s1 : chase;
            }
            else if (c0 || c1) { if (t0 <= t1) plans[0].goal = s0; else plans[1].goal = s1; }
            else plans[Flat(p0, ball) <= Flat(p1, ball) ? 0 : 1].goal = chase;
        }
        else if (style == HomeControl.BothChase) plans[0].goal.x = plans[1].goal.x = _ball.Position.x;
        SetMoves(ref plans[0], p0, side);
        SetMoves(ref plans[1], p1, side);
    }

    private static void SetMoves(ref Plan plan, Vector3 pos, float side)
    {
        float dx = plan.goal.x - pos.x, dz = plan.goal.z - pos.z;
        bool goX = Mathf.Abs(dx) > 0.1f, goZ = Mathf.Abs(dz) > 0.1f;
        plan.x = !goX ? 0 : dx * side > 0f ? 1 : 2;
        plan.z = !goZ ? 0 : dz * side < 0f ? 1 : 2;
    }

    private static Vector3 Follow(Plan plan, Vector3 pos, float side)
    {
        SetMoves(ref plan, pos, side);                                             // stop on the goal, don't run past it
        return PlayerModel.Step(pos, plan.x, plan.z, side, Time.fixedDeltaTime);
    }

    // ---- Referee ----

    private void OnBallEvent(BallEvent evt, Vector3 pos)
    {
        if (_ending) return;
        bool onReceiverSide = pos.z * _receiver > 0f;
        if (evt == BallEvent.FloorBounce)
        {
            if (!onReceiverSide && _bounces == 0) HitterFails();                    // never got over the net
            else if (onReceiverSide && ++_bounces >= 2) ReceiverFails();
        }
        else if (evt == BallEvent.Out || evt == BallEvent.Stopped)
        {
            if (_bounces > 0) ReceiverFails(); else HitterFails();
        }
        else if (_bounces == 0 && (evt == BallEvent.NetHit || (evt == BallEvent.WallBounce && onReceiverSide))) HitterFails();
    }

    private void ReceiverFails()
    {
        if (_receiver > 0f)
        {
            _missed++;
            Stat("BallReturned", 0f);
            Finish("Lost");
        }
        else Finish("Won");
    }

    private void HitterFails() => Finish(_receiver > 0f ? "Won" : "Lost");

    private void Reward(float r)
    {
        if (_group != null) _group.AddGroupReward(r);
        else foreach (var agent in _home) agent.AddReward(r);
    }

    private void Finish(string result)
    {
        if (result == "Won") { _won++; Reward(_pointReward); }
        else if (result == "Lost") { _lost++; Reward(-_pointReward); }
        foreach (string r in new[] { "Won", "Lost", "Draw" }) Stat("Result/" + r, r == result ? 1f : 0f);
        Stat("ReturnsPerRally", _homeReturns);
        Stat("RallySeconds", Time.time - _startTime);

        _rallies++;
        if (_logEvery > 0 && _rallies % _logEvery == 0)
            Debug.Log($"Positioning drill ({_homeControl}): {_rallies} rallies | balls returned {100f * _returned / Mathf.Max(1, _returned + _missed):F1}% | " +
                      $"returns per rally {(float)_returned / _rallies:F2} | won {100f * _won / _rallies:F1}%  lost {100f * _lost / _rallies:F1}%  " +
                      $"draw {100f * (_rallies - _won - _lost) / _rallies:F1}%");
        _ending = true;                                                             // the episode ends in the next FixedUpdate
    }

    private void EndRally()
    {
        // A draw is a time limit, not a result: tell the trainer the rally was cut off
        if (_group != null) { if (_draw) _group.GroupEpisodeInterrupted(); else _group.EndGroupEpisode(); }
        else foreach (var agent in _home) { if (_draw) agent.EpisodeInterrupted(); else agent.EndEpisode(); }
        StartRally();
    }
}