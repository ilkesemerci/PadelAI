using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using System.Collections.Generic;
using Unity.VisualScripting;
using Unity.MLAgents.Policies;
using Unity.IO.LowLevel.Unsafe;
using UnityEngine.InputSystem;
using System.Linq;
using UnityEngine.Scripting;
using UnityEngine.UI;

// Configure the Teams
public enum Team
{
    Home = 0,
    Away = 1
}

public class PadelPlayer : Agent
{
    private List<PadelPlayer> AgentList = new List<PadelPlayer>();

    public Team team;

    [Header("References")]
    [SerializeField] private BallPhysics _ball;
    [SerializeField] private CapsuleCollider _collider;
    [SerializeField] private Transform _net;
    [SerializeField] private Transform _targetCursor; // NEW: Drag a visual cursor/decal here to see where the agent aims

    [Header("UI References")]
    [SerializeField] private Image _shotMeterImage;
    [SerializeField] private Canvas _playerUICanvas;

    [Header("Movement Settings")]
    [SerializeField] private float _walkSpeed = 10f;
    [SerializeField] private float _runSpeed = 15f;
    [SerializeField] private float _lateralWalkSpeed = 5f;
    [SerializeField] private float _lateralRunSpeed = 10f;

    [Header("Aiming Settings")]
    [SerializeField] private float _aimSpeed = 15f;
    private Vector3 _currentAimPosition;

    [Header("Charge Settings")]
    private float _maxCharge = 0.6f;          // shot power maps to a charge of 0.._maxCharge (sweet spot 0.48–0.54)
    private float _chargeStartTime = -1f;     // Heuristic (keyboard) only: when Space was pressed

    private Vector3 _agentOnePosition = new Vector3(2.5f,2.9f,6f);
    private Vector3 _agentTwoPosition = new Vector3(-2.5f,2.9f,6f);
    private Vector3 _agentThreePosition = new Vector3(2.5f,2.9f,-6f);
    private Vector3 _agentFourPosition = new Vector3(-2.5f,2.9f,-6f);

    private Rigidbody _rb;
    private Vector3 _initialPos;
    private float _prevBallDist;
    private float _prevReadyDist;    // distance to my ready position (my starting spot) last step
    private bool _waitingForLanding; // I hit the ball and haven't seen where it landed yet
    private bool _myZoneIsLeft;      // my half of our side: left (x < 0) or right (x > 0) of the centre line
    private IPadelReferee _env; // WAS PADELENVIRONMENTMANAGER BEFORE

    public bool ZoneIsLeft => _myZoneIsLeft;
    public Vector3 ServeSpot => new Vector3(_initialPos.x, _initialPos.y, Mathf.Sign(_initialPos.z) * (Court.ServiceLine + 1f)); // 1 m behind my service line
    private bool IsServing => _env.Server == this && _ball.LastHitterTeam == null;
    // My turn to hit: before the serve only the server; after that, the team that didn't hit last
    private bool MyTurn => _ball.LastHitterTeam == null ? _env.Server == this : _ball.LastHitterTeam != team;
    // The ball must have crossed to my side before I can hit it (no reaching over the net)
    private bool BallOnMySide => Mathf.Sign(_ball.Position.z) == Mathf.Sign(_initialPos.z);
    private bool CanHit => MyTurn && BallOnMySide && Vector3.Distance(transform.localPosition, _ball.Position) < PlayerModel.HitReach;

    private BehaviorParameters _behaviorParameters;

    private void Start()
    {
        PadelPlayer[] agentsInScene = Object.FindObjectsByType<PadelPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        AgentList = new List<PadelPlayer>(agentsInScene);
        _env.Log($"Found {AgentList.Count} agents in the scene.");
    }
    public override void Initialize()
    {
        _behaviorParameters = GetComponent<BehaviorParameters>();

        // Check the agent's team, and assign its values
        // We use sibling index to determine if this is player 1 or 2 for the team
        bool isFirstPlayer = transform.GetSiblingIndex() % 2 == 0;

        if (_behaviorParameters.TeamId == (int)Team.Home)
        {
            team = Team.Home;
            _initialPos = isFirstPlayer ? _agentOnePosition : _agentTwoPosition;
            transform.localRotation = Quaternion.Euler(0f,180f,0f);
        }
        else
        {
            team = Team.Away;
            _initialPos = isFirstPlayer ? _agentThreePosition : _agentFourPosition;
            if(_playerUICanvas != null) _playerUICanvas.transform.localRotation = Quaternion.Euler(90f,180f,0f);
        }

        _myZoneIsLeft = _initialPos.x < 0;
        _env = transform.root.GetComponentInChildren<IPadelReferee>();

        _rb = GetComponent<Rigidbody>();
        _ball.OnBallEvent += OnBallEvent;
        // Configure the rb settings after

    }

    // UPDATED: Now uses pure Discrete Actions mapped from Branch 0 and 1
    public void MoveAgent(int actionX, int actionZ, float activeSpeed)
    {
        var dirToGo = Vector3.zero;

        // X Movement 
        if (actionX == 1) dirToGo += -transform.right;
        else if (actionX == 2) dirToGo += transform.right;

        // Z Movement 
        if (actionZ == 1) dirToGo += transform.forward;
        else if (actionZ == 2) dirToGo += -transform.forward;

        // Apply speed modifiers
        if (actionX != 0) activeSpeed *= 0.6f; // slower speed on X axis movements
        if (actionZ == 2) activeSpeed *= 0.6f; // slower backward speed

        // Apply custom kinematic movement
        if (dirToGo != Vector3.zero)
        {
            // Normalize the direction, multiply by speed and time, then add to current position
            Vector3 movement = dirToGo.normalized * activeSpeed * Time.fixedDeltaTime;
            
            // Solid court: stay between the side walls, the back wall and the net, on my own side
            // (kinematic bodies pass through colliders, so the walls are enforced here).
            // transform.position, not _rb.position: after a reset teleport the Rigidbody only catches up at the next physics step
            Vector3 next = transform.parent.InverseTransformPoint(transform.position + movement);
            float side = Mathf.Sign(_initialPos.z);                       // +1 Home side, -1 Away side
            next.x = Mathf.Clamp(next.x, -(Court.HalfWidth - Court.PlayerMargin), Court.HalfWidth - Court.PlayerMargin);
            next.z = side * Mathf.Clamp(next.z * side, Court.NetGap, Court.HalfLength - Court.PlayerMargin);

            // Serving: stay behind the service line and in my own half until the serve is hit
            if (IsServing)
            {
                next.z = side * Mathf.Max(next.z * side, Court.ServiceLine);
                next.x = _myZoneIsLeft ? Mathf.Min(next.x, 0f) : Mathf.Max(next.x, 0f);
            }
            _rb.MovePosition(transform.parent.TransformPoint(next));
        }
    }

    public override void OnEpisodeBegin()
    {
        transform.localPosition = _env.Server == this ? ServeSpot : _initialPos;

        // Reset the aiming cursor to the center of the opponent's side
        float defaultZ = (team == Team.Home) ? -5f : 5f;
        _currentAimPosition = new Vector3(0f, 1.9f, defaultZ);
        if (_targetCursor != null) _targetCursor.localPosition = _currentAimPosition;

        _prevBallDist = Vector3.Distance(transform.localPosition, _ball.Position);
        _prevReadyDist = Vector3.Distance(transform.localPosition, _initialPos);
        _waitingForLanding = false;
    }

    // Second serve: back to my serve spot. Reset the distance memories so the jump isn't rewarded or punished.
    public void ReturnToServeSpot()
    {
        transform.localPosition = ServeSpot;
        _prevBallDist = Vector3.Distance(transform.localPosition, _ball.Position);
        _prevReadyDist = Vector3.Distance(transform.localPosition, _initialPos);
    }

    // Drills: move my home spot (ready position and which half is mine) and put me there
    public void SetHomeSpot(Vector3 localPosition)
    {
        _initialPos = localPosition;
        _myZoneIsLeft = localPosition.x < 0;
        transform.localPosition = localPosition;
        _prevBallDist = Vector3.Distance(transform.localPosition, _ball.Position);
        _prevReadyDist = 0f;
    }

    // Home is rotated 180°, so flip x/z for Home: both teams then see the court the same way
    private Vector3 Mirror(Vector3 v) => team == Team.Home ? new Vector3(-v.x, v.y, -v.z) : v;

    public override void CollectObservations(VectorSensor sensor)
    {
        sensor.AddObservation(Mirror(_ball.Position - transform.localPosition)); // where the ball is, relative to me (3)
        sensor.AddObservation(Mirror(_ball.Velocity));                           // ball velocity (3)
        sensor.AddObservation(Mirror(transform.localPosition));                  // my position on the court (3)
        sensor.AddObservation(CanHit ? 1f : 0f);                                 // a swing now would hit the ball (1)
        sensor.AddObservation(Mirror(_currentAimPosition));                      // my own aim target (3)
        sensor.AddObservation(Mirror(_initialPos).x > 0 ? 1f : -1f);             // which half is mine (1)
        sensor.AddObservation(IsServing ? 1f : 0f);                              // I have to serve now (1)

        // The other three players relative to me: my partner first, then the opponents from my left to my right (3 x 2)
        foreach (var p in _env.OthersOf(this).OrderBy(p => p.team != team).ThenBy(p => Mirror(p.localPosition).x))
        {
            Vector3 d = Mirror(p.localPosition - transform.localPosition);
            sensor.AddObservation(new Vector2(d.x, d.z));
        }

        // Where the ball will next touch the floor (ignoring walls and net), relative to me (2)
        Vector3 land = Mirror(PredictLanding() - transform.localPosition);
        sensor.AddObservation(new Vector2(land.x, land.z));
    }

    // Simple ballistic prediction of the ball's next floor contact
    private Vector3 PredictLanding()
    {
        const float g = 9.81f;
        Vector3 p = _ball.Position, v = _ball.Velocity;
        float drop = Mathf.Max(0f, p.y - (_ball.FloorY + 0.1f));                 // height above floor contact (ball radius 0.1)
        float t = (v.y + Mathf.Sqrt(v.y * v.y + 2f * g * drop)) / g;           // time until it reaches the floor
        return p + new Vector3(v.x, 0f, v.z) * t;
    }

    /// <summary>
    /// Working on full dicrete actions logic
    /// </summary>
    /// <param name="actions"> [0] --> X movement (0 = Idle, 1 = Left, 2 = Right),
    ///                        [1] --> Z movement(0 = Idle, 1 = Forward, 2 = Backward),
    ///                        [2] --> Shot type (0 = Normal, 1 = Lob, 2 = Power), 
    ///                        [3] --> Swing (0 = No, 1 = Hit the ball now if I can)
    ///          Continuous:   [0], [1] --> aim cursor movement, [2] --> shot power (-1..1 → charge 0..0.6) </param>
    public override void OnActionReceived(ActionBuffers actions)
    {
        // Individual rewards
        //AddReward(1f);

        // Let's say we got the point, reward the group
        //_agentGroup.AddGroupReward(1f);

        // And same way, if we lose a point, punish the group
        //_agentGroup.AddGroupReward(-1f);

        // If our goal as a group is reached
        //_agentGroup.EndGroupEpisode();

        // If time runs out, or we need to interrupt the episode
        //_agentGroup.GroupEpisodeInterrupted();

        int shotType = actions.DiscreteActions[2];
        bool swing = actions.DiscreteActions[3] == 1;

        // NEW: Aiming Logic using Continuous Actions
        float aimX = Mathf.Clamp(actions.ContinuousActions[0], -1f, 1f);
        float aimZ = Mathf.Clamp(actions.ContinuousActions[1], -1f, 1f);
        UpdateTargetCursor(aimX, aimZ);

        // Shot power is chosen directly: -1..1 maps to a charge of 0.._maxCharge (no holding a button for RL)
        float charge = (Mathf.Clamp(actions.ContinuousActions[2], -1f, 1f) + 1f) * 0.5f * _maxCharge;
        if (_shotMeterImage != null) _shotMeterImage.fillAmount = charge / _maxCharge; // shows the chosen power

        if (swing && CanHit) ExecuteShot(shotType, charge);

        MoveAgent(actions.DiscreteActions[0], actions.DiscreteActions[1], PlayerModel.WalkSpeed);

        // Reward closing the distance to the ball when it's my turn and the ball is in my half
        float ballDist = Vector3.Distance(transform.localPosition, _ball.Position);
        bool isMyBall = MyTurn && (_ball.Position.x < 0) == _myZoneIsLeft;
        if (isMyBall) AddReward((_prevBallDist - ballDist) * 0.05f);
        _prevBallDist = ballDist;

        // Not my ball (partner's or opponents' turn): move back toward my ready position to cover my half
        float readyDist = Vector3.Distance(transform.localPosition, _initialPos);
        if (!isMyBall) AddReward((_prevReadyDist - readyDist) * 0.02f);
        _prevReadyDist = readyDist;

        // Penalty for every step spent past the centre line (x = 0), in my partner's half
        if ((transform.localPosition.x < 0) != _myZoneIsLeft) AddReward(-0.005f);

    }

    private void UpdateTargetCursor(float aimX, float aimZ)
    {
        if(team == Team.Home)
        {
            // 1. Move the cursor relative to its current position
            _currentAimPosition.x += -aimX * _aimSpeed * Time.deltaTime;
            _currentAimPosition.z += -aimZ * _aimSpeed * Time.deltaTime;
        }
        else
        {
            _currentAimPosition.x += aimX * _aimSpeed * Time.deltaTime;
            _currentAimPosition.z += aimZ * _aimSpeed * Time.deltaTime;
        }
        

        // 2. Clamp X to the court's side walls (-5m to 5m)
        _currentAimPosition.x = Mathf.Clamp(_currentAimPosition.x, -(Court.HalfWidth - 0.3f), Court.HalfWidth - 0.3f);

        // 3. Clamp Z to the opponent's exact half of the court
        if (team == Team.Home) 
        {
            // Home team aims at Away side (0 to -9.87m, avoiding the net)
            _currentAimPosition.z = Mathf.Clamp(_currentAimPosition.z, -(Court.HalfLength - 0.5f), -0.5f); // not into the back wall
        } 
        else 
        {
            // Away team aims at Home side (0 to 9.87m, avoiding the net)
            _currentAimPosition.z = Mathf.Clamp(_currentAimPosition.z, 0.5f, Court.HalfLength - 0.5f); // not into the back wall
        }

        // 3b. While serving, keep the aim where a serve can land in the diagonal service box:
        //     shallower than ~4.5 m a flat serve hits the net, deeper than ~6.9 m it lands past the service line,
        //     and it has to be on the other half from the server (scatter needs a little margin from the centre line)
        if (IsServing)
        {
            float depth = Mathf.Clamp(Mathf.Abs(_currentAimPosition.z), 4.6f, 6.6f);
            _currentAimPosition.z = Mathf.Sign(_currentAimPosition.z) * depth;

            _currentAimPosition.x = _initialPos.x > 0
                ? Mathf.Clamp(_currentAimPosition.x, -(Court.HalfWidth - 0.3f), -0.4f)
                : Mathf.Clamp(_currentAimPosition.x, 0.4f, Court.HalfWidth - 0.3f);
        }

        // 4. Show it on the cursor (display only: in the Training Scene several players share one cursor,
        //    so the aim itself always comes from _currentAimPosition)
        if (_targetCursor != null) _targetCursor.localPosition = _currentAimPosition;
    }

    // NEW: Shot Meter Logic
    private void ExecuteShot(int shotType, float chargeAmount)
    {
        float sweetSpotMin = 0.40f; // was 48
        float sweetSpotMax = 0.56f; // was 54

        float powerMultiplier;
        float inaccuracyRadius;

        if (chargeAmount >= sweetSpotMin && chargeAmount <= sweetSpotMax)
        {
            powerMultiplier = 1.0f;
            inaccuracyRadius = 0.0f;
            AddReward(0.1f); // touching is cheap; landing it on the other side pays (OnBallEvent)
            _env.Log($"PERFECT TIMING! Green Release (Type {shotType})!");
        }
        else if (chargeAmount > sweetSpotMax)
        {
            powerMultiplier = 1.6f; 
            inaccuracyRadius = 2.5f; 
            AddReward(-0.01f);
            _env.Log($"OVERCHARGED! Late Release (Type {shotType})!");
        }
        else
        {
            float chargeRatio = chargeAmount / sweetSpotMin;
            powerMultiplier = Mathf.Max(0.4f, chargeRatio); 
            inaccuracyRadius = Mathf.Lerp(3.0f, 0.5f, chargeRatio); 
            AddReward(chargeRatio * 0.1f);
            _env.Log($"UNDERCHARGED! Early Release (Type {shotType})!");
        }

        // Apply the scatter radius to the current cursor position
        if (_ball != null)
        {
            Vector2 randomOffset = UnityEngine.Random.insideUnitCircle * inaccuracyRadius;
            Vector3 finalTargetPosition = new Vector3(
                _currentAimPosition.x + randomOffset.x,
                _currentAimPosition.y,
                _currentAimPosition.z + randomOffset.y
            );

            // determine arc height based on the shot type
            float arcHeight = 1.5f; // Shot Type = Normal

            if(shotType == 1) arcHeight = 4.5f; // Shot Type = Lob

            if(shotType == 2) arcHeight = 0.9f; // Shot Type = Power

            // Calculate perfect velocity needed to hit the target
            Vector3 idealVelocity = _ball.VelocityToLandAt(_ball.Position,
                                                         finalTargetPosition.x,
                                                         finalTargetPosition.z, arcHeight);

            // If they greened it (1.0), it lands perfectly. If overcharged (1.6), it flies out.
            Vector3 finalVelocity = idealVelocity * powerMultiplier;
            bool isServe = _ball.LastHitterTeam == null;      // before Launch: nobody has hit yet this point
            _ball.Launch(finalVelocity, team);
            _waitingForLanding = !isServe;                    // serves are judged by the manager (service box)
            _env.RecordHit(this, perfect: inaccuracyRadius == 0f); // only perfect timing has zero scatter
        }

        // TODO: Pass the powerMultiplier and inaccuracyRadius to the BallPhysics script!
    }

    // UPDATED: Now maps keyboard inputs exclusively to Discrete Branches 
    public override void Heuristic(in ActionBuffers actionsOut)
    {
       var discreteActions = actionsOut.DiscreteActions;
        var continuousActions = actionsOut.ContinuousActions;

        // --- DISCRETE MOVEMENT & CHARGE ---
        int moveX = 0;
        int moveZ = 0;

        if(Keyboard.current != null)
        {
            if(Keyboard.current.aKey.isPressed) moveX = 1; // Left
            if(Keyboard.current.dKey.isPressed) moveX = 2; // Right

            if(Keyboard.current.wKey.isPressed) moveZ = 1; // Forward
            if(Keyboard.current.sKey.isPressed) moveZ = 2; // Backward
        }

        // Hold Space to charge, release to swing: the hold time becomes the shot power
        bool space = Keyboard.current != null && Keyboard.current.spaceKey.isPressed;
        if (space && _chargeStartTime < 0f) _chargeStartTime = Time.time;
        float held = _chargeStartTime < 0f ? 0f : Mathf.Min(Time.time - _chargeStartTime, _maxCharge);
        bool released = !space && _chargeStartTime >= 0f;
        if (!space) _chargeStartTime = -1f;
        discreteActions[0] = moveX;
        discreteActions[1] = moveZ;
        discreteActions[2] = 0; // always shot normal on heuristic mode
        discreteActions[3] = released ? 1 : 0;              // swing on release
        continuousActions[2] = held / _maxCharge * 2f - 1f;  // charge 0.._maxCharge → power -1..1

        // --- CONTINUOUS AIMING (Arrow Keys) ---
        float aimX = 0f;
        float aimZ = 0f;

        if(Keyboard.current != null)
        {
            if(Keyboard.current.leftArrowKey.isPressed) aimX -= 1f;
            if(Keyboard.current.rightArrowKey.isPressed) aimX += 1f;
            if(Keyboard.current.upArrowKey.isPressed) aimZ += 1f; // Aim deeper
            if(Keyboard.current.downArrowKey.isPressed) aimZ -= 1f; // Aim closer to net
        }

        continuousActions[0] = aimX;
        continuousActions[1] = aimZ;
    }

    // Judge my last shot by its first floor bounce: other side = good, my side / net / out = bad
    private void OnBallEvent(BallEvent evt, Vector3 pos)
    {
        if (!_waitingForLanding || evt == BallEvent.WallBounce) return;
        _waitingForLanding = false;
        if (_env.JudgesLandings) return;  // a drill referee judges the landing itself
        if (_ball.LastHitterTeam != team) return; // an opponent volleyed it first
        bool landedOnOtherSide = evt == BallEvent.FloorBounce && (team == Team.Home ? pos.z < 0 : pos.z > 0);
        AddReward(landedOnOtherSide ? 1.0f : -0.5f);
    }

    private void OnCollisionEnter(Collision other)
    {
        var obj = other.gameObject.tag;
        // Walls are solid now (see MoveAgent), so a touch is only counted for the stats: no penalty, no episode end
        if(obj == "Glass" || obj == "Net" || obj == "Cage") _env.RecordCollision();
    }
}
