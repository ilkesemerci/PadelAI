using System.Collections.Generic;
using UnityEngine;
using Unity.MLAgents;

/// Return drill referee. A scripted server serves random legal serves to one learning receiver (a normal PadelPlayer,
/// Team Id 0 / Home side z > 0). The serve must bounce in the box; the receiver may play it after the bounce, also off
/// its own glass. The return is good if its first contact is the floor on the server's side. One serve per episode.
public class ReturnDrillManager : MonoBehaviour, IPadelReferee
{
    private enum Phase { WaitingToServe, ServeInFlight, ServeBounced, ReturnInFlight, Ending }

    [Header("References")]
    [SerializeField] private BallPhysics _ball;
    [SerializeField] private PadelPlayer _receiver;
    [SerializeField] private Transform _partner;        // placeholders: plain objects, no Agent, no collider
    [SerializeField] private Transform _server;
    [SerializeField] private Transform _netPlayer;

    [Header("Positions (same as the full game)")]
    [SerializeField] private float _playerX = 2.5f;
    [SerializeField] private float _playerY = 2.9f;
    [SerializeField] private float _readyZ = 6f;
    [SerializeField] private float _placeholderSpeed = 6f;  // the server walks to its ready spot after serving

    [Header("Scripted serves")]
    [SerializeField] private float _serveDelayMin = 0.3f;   // random wait before each serve (s)
    [SerializeField] private float _serveDelayMax = 1.0f;
    [SerializeField] private float _targetXMin = 0.35f;     // distance from the centre line, into the receiver's half
    [SerializeField] private float _targetXMax = 4.6f;

    [Header("Rewards")]
    [SerializeField] private float _returnInReward = 1f;
    [SerializeField] private float _depthBonus = 0.25f;     // full at 8 m+ from the net
    [SerializeField] private float _spaceBonus = 0.25f;     // full at 3 m+ from both opponents
    [SerializeField] private float _contactFailPenalty = -0.5f;
    [SerializeField] private float _noContactPenalty = -1f;

    [Header("Drill")]
    [SerializeField] private float _pointTimeLimit = 8f;    // seconds after the serve
    [SerializeField] private bool _registerInGroup = false; // tick only for the MA-POCA run (a group of one)
    [SerializeField] private bool _verboseLogs = false;     // PadelPlayer's shot logs
    [SerializeField] private int _logEvery = 1000;          // Debug.Log the totals every N points (0 = off)

    private static readonly string[] ServeNames = { "Flat", "Mid", "Lob" };
    private static readonly float[] ServeApex  = { 1.5f, 3.0f, 4.5f };
    private static readonly float[] ServeZMin  = { 4.4f, 1.6f, 1.2f };
    private static readonly float[] ServeZMax  = { 6.4f, 6.6f, 6.6f };
    private static readonly string[] Reasons =
        { "DoubleBounce", "Escaped", "ServeVolley", "Timeout", "Net", "WallFirst", "OwnSide", "OutAfterHit" };
    private const float BallRadius = 0.1f, LineHalf = 0.025f;

    private static int _total, _in;                          // totals over all courts
    private static readonly int[] _totalBy = new int[3], _inBy = new int[3];

    private Phase _phase;
    private float _side;            // +1 / -1: the server's x side
    private int _serveType;
    private float _serveAt, _serveTime;
    private int _wallsSinceBounce;
    private bool _contact, _hitAfterWall, _interrupted;
    private SimpleMultiAgentGroup _group;

    // ---- IPadelReferee ----
    public PadelPlayer Server => null;                       // scripted server: the receiver never serves
    public bool JudgesLandings => true;
    public void RecordCollision() { }
    public void Log(string message) { if (_verboseLogs) Debug.Log(message); }
    public IEnumerable<OtherPlayer> OthersOf(PadelPlayer me)
    {
        yield return new OtherPlayer(Team.Home, _partner.localPosition);
        yield return new OtherPlayer(Team.Away, _server.localPosition);
        yield return new OtherPlayer(Team.Away, _netPlayer.localPosition);
    }

    public void RecordHit(PadelPlayer hitter, bool perfect)
    {
        Stat("Return/PerfectShot", perfect ? 1f : 0f);
        if (_phase == Phase.ServeInFlight) { Finish(false, "ServeVolley", _ball.Position); return; }  // must bounce first
        if (_phase != Phase.ServeBounced) return;
        _contact = true;
        _hitAfterWall = _wallsSinceBounce > 0;
        _phase = Phase.ReturnInFlight;
    }

    private static void Stat(string name, float value) => Academy.Instance.StatsRecorder.Add(name, value);
    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

    private void Start()
    {
        _ball.OnBallEvent += OnBallEvent;
        if (_registerInGroup) { _group = new SimpleMultiAgentGroup(); _group.RegisterAgent(_receiver); }
        SetupServe();
    }

    private void OnDestroy()
    {
        if (_ball != null) _ball.OnBallEvent -= OnBallEvent;
    }

    private void FixedUpdate()
    {
        switch (_phase)
        {
            case Phase.Ending:
                if (_group != null) { if (_interrupted) _group.GroupEpisodeInterrupted(); else _group.EndGroupEpisode(); }
                else { if (_interrupted) _receiver.EpisodeInterrupted(); else _receiver.EndEpisode(); }
                SetupServe();                                 // after EndEpisode: moves the receiver to its new spot
                return;
            case Phase.WaitingToServe:
                if (Time.time >= _serveAt) LaunchServe();
                return;
        }

        // Ball in play: the server walks to its ready spot, and the point has a time limit
        Vector3 ready = new Vector3(_side * _playerX, _playerY, -_readyZ);
        _server.localPosition = Vector3.MoveTowards(_server.localPosition, ready, _placeholderSpeed * Time.fixedDeltaTime);
        if (Time.time - _serveTime > _pointTimeLimit) Finish(false, "Timeout", _ball.Position);
    }

    private void SetupServe()
    {
        _side = Random.value < 0.5f ? 1f : -1f;
        _serveType = Random.Range(0, ServeNames.Length);

        Vector3 serveSpot = new Vector3(_side * _playerX, _playerY, -(Court.ServiceLine + 1f));
        _server.localPosition = serveSpot;
        _netPlayer.localPosition = new Vector3(-_side * _playerX, _playerY, -_readyZ);
        _partner.localPosition = new Vector3(_side * _playerX, _playerY, _readyZ);

        _ball.PlaceAt(serveSpot + new Vector3(0f, 0.6f, 0.6f));                     // before the receiver: distance memory
        _receiver.SetHomeSpot(new Vector3(-_side * _playerX, _playerY, _readyZ));   // diagonal to the server

        _serveAt = Time.time + Random.Range(_serveDelayMin, _serveDelayMax);
        _wallsSinceBounce = 0;
        _contact = _hitAfterWall = _interrupted = false;
        _phase = Phase.WaitingToServe;
    }

    private void LaunchServe()
    {
        float tx = -_side * Random.Range(_targetXMin, _targetXMax);
        float tz = Random.Range(ServeZMin[_serveType], ServeZMax[_serveType]);
        _ball.Launch(_ball.VelocityToLandAt(_ball.Position, tx, tz, ServeApex[_serveType]), Team.Away);
        _serveTime = Time.time;
        _phase = Phase.ServeInFlight;
    }

    private void OnBallEvent(BallEvent evt, Vector3 pos)
    {
        switch (_phase)
        {
            case Phase.ServeInFlight:
                bool inBox = evt == BallEvent.FloorBounce
                    && pos.z > 0f
                    && pos.z - BallRadius <= Court.ServiceLine + LineHalf
                    && pos.x * _side <= BallRadius + LineHalf;
                Stat("Return/BadServe", inBox ? 0f : 1f);
                if (inBox) _phase = Phase.ServeBounced;
                else { _interrupted = true; _phase = Phase.Ending; }   // scripted serve missed: throw the point away
                return;

            case Phase.ServeBounced:                                     // receiver hasn't hit yet
                if (evt == BallEvent.WallBounce) { _wallsSinceBounce++; return; }   // off the glass: still playable
                Finish(false, evt == BallEvent.FloorBounce ? "DoubleBounce" : "Escaped", pos);
                return;

            case Phase.ReturnInFlight:
                if (evt == BallEvent.WallBounce && pos.z > 0f) return;   // off my own glass: legal
                if (evt == BallEvent.FloorBounce && pos.z < 0f) { Finish(true, "In", pos); return; }
                Finish(false, evt == BallEvent.NetHit ? "Net"
                            : evt == BallEvent.WallBounce ? "WallFirst"
                            : evt == BallEvent.FloorBounce ? "OwnSide" : "OutAfterHit", pos);
                return;
        }
    }

    private void Finish(bool success, string reason, Vector3 pos)
    {
        float reward;
        if (success)
        {
            float depth = Mathf.Clamp01((-pos.z - 3f) / 5f);
            float space = Mathf.Clamp01(Mathf.Min(Flat(pos, _server.localPosition), Flat(pos, _netPlayer.localPosition)) / 3f);
            float bonus = _depthBonus * depth + _spaceBonus * space;
            reward = _returnInReward + bonus;
            Stat("Return/Bonus", bonus);
            Stat("Return/Depth", -pos.z);
        }
        else reward = _contact ? _contactFailPenalty : _noContactPenalty;
        _receiver.AddReward(reward);

        Stat("Return/In", success ? 1f : 0f);
        Stat("Return/InBy" + ServeNames[_serveType], success ? 1f : 0f);
        Stat("Return/Contact", _contact ? 1f : 0f);
        if (_contact) Stat("Return/AfterWall", _hitAfterWall ? 1f : 0f);
        foreach (string r in Reasons) Stat("Return/Fail/" + r, r == reason ? 1f : 0f);

        _total++; _totalBy[_serveType]++;
        if (success) { _in++; _inBy[_serveType]++; }
        if (_logEvery > 0 && _total % _logEvery == 0)
            Debug.Log($"Return drill: {_total} points, in {100f * _in / _total:F1}% | " +
                      $"Flat {100f * _inBy[0] / Mathf.Max(1, _totalBy[0]):F1}%  Mid {100f * _inBy[1] / Mathf.Max(1, _totalBy[1]):F1}%  " +
                      $"Lob {100f * _inBy[2] / Mathf.Max(1, _totalBy[2]):F1}%");

        _phase = Phase.Ending;          // the episode ends in the next FixedUpdate
    }
}