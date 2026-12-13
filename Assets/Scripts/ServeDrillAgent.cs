using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;

/// One serve per episode. The agent sees its side and whether it is the first or second serve, then picks a target,
/// a shot type and a power in a single decision. The ball flies for real (BallPhysics); the first bounce is judged
/// with the same service-box rule as PadelEnvironmentManager.
/// Do NOT add a Decision Requester: this agent requests exactly one decision per episode itself.
public class ServeDrillAgent : Agent
{
    [Header("References")]
    [SerializeField] private BallPhysics _ball;
    [SerializeField] private Transform _targetMarker;       // optional: shows where the agent aimed

    [Header("Server")]
    [SerializeField] private float _serverX = 2.5f;         // |x| of the serve spot (the players' start x)
    [SerializeField] private float _serverY = 2.9f;         // player height in the Training Environment

    [Header("Target ranges (server on the -z side, receiving box at z > 0)")]
    [SerializeField] private float _targetXMax = 5.0f;      // distance from the centre line, into the receiving half
    [SerializeField] private float _targetZMin = 3.5f;      // shallowest target
    [SerializeField] private float _targetZMax = 7.2f;      // deepest target (the service line is at 6.95)

    [Header("Rewards (same values as PadelEnvironmentManager)")]
    [SerializeField] private float _serveInReward = 1.5f;
    [SerializeField] private float _firstFaultPenalty = -0.2f;
    [SerializeField] private float _doubleFaultPenalty = -1f;
    [SerializeField] private float _missDistancePenalty = -0.5f;   // times clamp01(distance to the box centre / 6 m)

    [Header("Drill")]
    [SerializeField, Range(0f, 1f)] private float _secondServeChance = 0.5f;
    [SerializeField] private float _flightTimeout = 4f;     // seconds to wait for the first bounce
    [SerializeField] private bool _registerInGroup = false; // tick only for an MA-POCA run (a group of one)

    [Header("Evaluation")]
    [SerializeField] private int _logEvery = 1000;          // Debug.Log the totals every N serves (0 = off)

    private const float BallRadius = 0.1f, LineHalf = 0.025f;   // lines are 5 cm wide; a ball touching a line is in
    private static readonly string[] FailTypes = { "Net", "Wall", "Long", "WrongHalf", "OwnSide", "Timeout" };
    private static int _served, _in, _firstServed, _firstIn;    // totals over all courts

    private float _side = 1f;       // +1 / -1: the server's x side
    private bool _secondServe;
    private bool _waiting;          // ball launched, first bounce not seen yet
    private float _launchTime;
    private SimpleMultiAgentGroup _group;

    private static void Stat(string name, float value) => Academy.Instance.StatsRecorder.Add(name, value);

    public override void Initialize()
    {
        _ball.OnBallEvent += OnBallEvent;
        if (_registerInGroup) { _group = new SimpleMultiAgentGroup(); _group.RegisterAgent(this); }
    }

    private void OnDestroy()
    {
        if (_ball != null) _ball.OnBallEvent -= OnBallEvent;
    }

    public override void OnEpisodeBegin()
    {
        _side = Random.value < 0.5f ? 1f : -1f;
        _secondServe = Random.value < _secondServeChance;
        _waiting = false;

        // The server always stands on the -z side (like the Away team), so the receiving box is at z > 0
        Vector3 spot = new Vector3(_side * _serverX, _serverY, -(Court.ServiceLine + 1f));
        transform.localPosition = spot;
        _ball.PlaceAt(spot + new Vector3(0f, 0.6f, 0.6f));      // waist high, a little towards the net

        RequestDecision();                                      // exactly one decision per episode
    }

    public override void CollectObservations(VectorSensor sensor)
    {
        sensor.AddObservation(_side);                           // which side I serve from (+1 / -1)
        sensor.AddObservation(_secondServe ? 1f : 0f);          // second serve: a fault now loses the point
    }

    public override void OnActionReceived(ActionBuffers actions)
    {
        if (_waiting) return;                                   // one serve per episode

        float ax = Mathf.Clamp(actions.ContinuousActions[0], -1f, 1f);
        float az = Mathf.Clamp(actions.ContinuousActions[1], -1f, 1f);
        float ap = actions.ContinuousActions[2];
        int shotType = actions.DiscreteActions[0];

        // The target is on the diagonal half: the opposite x side from the server
        float tx = -_side * Mathf.Lerp(0f, _targetXMax, (ax + 1f) * 0.5f);
        float tz = Mathf.Lerp(_targetZMin, _targetZMax, (az + 1f) * 0.5f);
        Vector3 aim = new Vector3(tx, Court.FloorY + 0.05f, tz);
        if (_targetMarker != null) _targetMarker.localPosition = aim;

        ShotModel.Shot shot = ShotModel.Compute(_ball, _ball.Position, aim, shotType, ShotModel.ChargeFromAction(ap));
        _ball.Launch(shot.Velocity, Team.Away);                 // Team is defined in PadelPlayer.cs
        _waiting = true;
        _launchTime = Time.time;

        Stat("Drill/PowerAction", ap);
        Stat("Drill/TargetX", Mathf.Abs(tx));
        Stat("Drill/TargetZ", tz);
        Stat("Drill/ShotType", shotType);
    }

    private void OnBallEvent(BallEvent evt, Vector3 pos)
    {
        if (!_waiting || evt == BallEvent.Stopped) return;      // the first real event of the serve decides

        bool inBox = evt == BallEvent.FloorBounce
            && pos.z > 0f                                                // other side of the net
            && pos.z - BallRadius <= Court.ServiceLine + LineHalf        // up to and including the service line
            && pos.x * _side <= BallRadius + LineHalf;                   // diagonal half, centre line included

        if (inBox) AddReward(_serveInReward);
        else
        {
            Vector2 centre = new Vector2(-_side * Court.HalfWidth * 0.5f, Court.ServiceLine * 0.5f);
            float miss = Vector2.Distance(new Vector2(pos.x, pos.z), centre);
            AddReward(_missDistancePenalty * Mathf.Clamp01(miss / 6f));
            AddReward(_secondServe ? _doubleFaultPenalty : _firstFaultPenalty);
        }
        Finish(inBox, Classify(evt, pos, inBox));
    }

    private static string Classify(BallEvent evt, Vector3 pos, bool inBox)
    {
        if (inBox) return "In";
        if (evt == BallEvent.NetHit) return "Net";
        if (evt != BallEvent.FloorBounce) return "Wall";                 // side/back wall, or out
        if (pos.z <= 0f) return "OwnSide";
        if (pos.z - BallRadius > Court.ServiceLine + LineHalf) return "Long";
        return "WrongHalf";
    }

    private void FixedUpdate()
    {
        if (_waiting && Time.time - _launchTime > _flightTimeout)
        {
            AddReward(_secondServe ? _doubleFaultPenalty : _firstFaultPenalty);
            Finish(false, "Timeout");
        }
    }

    private void Finish(bool inBox, string result)
    {
        _waiting = false;
        Stat("Serve/In", inBox ? 1f : 0f);
        Stat(_secondServe ? "Serve/SecondIn" : "Serve/FirstIn", inBox ? 1f : 0f);
        foreach (string f in FailTypes) Stat("Serve/Fail/" + f, f == result ? 1f : 0f);

        _served++; if (inBox) _in++;
        if (!_secondServe) { _firstServed++; if (inBox) _firstIn++; }
        if (_logEvery > 0 && _served % _logEvery == 0)
            Debug.Log($"Serve drill: {_served} serves, in {100f * _in / _served:F1}% | " +
                      $"first serves {_firstServed}, in {100f * _firstIn / Mathf.Max(1, _firstServed):F1}%");

        if (_group != null) _group.EndGroupEpisode(); else EndEpisode();   // OnEpisodeBegin starts the next serve
    }

    // Smoke test (Behavior Type = Heuristic Only): middle of the box, power inside the sweet spot, normal shot
    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var c = actionsOut.ContinuousActions;
        var d = actionsOut.DiscreteActions;
        c[0] = 0f; c[1] = 0f; c[2] = 0.6f;
        d[0] = 0;
    }
}