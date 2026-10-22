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
    private float _currentCharge = 0f;
    private float _maxCharge = 0.6f;
    private bool _isCharging = false;

    private Vector3 _agentOnePosition = new Vector3(2.5f,2.9f,6f);
    private Vector3 _agentTwoPosition = new Vector3(-2.5f,2.9f,6f);
    private Vector3 _agentThreePosition = new Vector3(2.5f,2.9f,-6f);
    private Vector3 _agentFourPosition = new Vector3(-2.5f,2.9f,-6f);

    private Rigidbody _rb;
    private Rigidbody _ballRb;
    private Vector3 _initialPos;
    private Vector3 _previousPos;
    private float _prevBallDist;
    private bool _waitingForLanding; // I hit the ball and haven't seen where it landed yet
    private bool _myZoneIsLeft;      // my half of our side: left (x < 0) or right (x > 0) of the centre line
    private PadelEnvironmentManager _env;

    public bool ZoneIsLeft => _myZoneIsLeft;
    public Vector3 ServeSpot => new Vector3(_initialPos.x, _initialPos.y, Mathf.Sign(_initialPos.z) * 8f); // behind my service line
    private bool IsServing => _env.Server == this && _ball.LastHitterTeam == null;
    // My turn to hit: before the serve only the server; after that, the team that didn't hit last
    private bool MyTurn => _ball.LastHitterTeam == null ? _env.Server == this : _ball.LastHitterTeam != team;

    private BehaviorParameters _behaviorParameters;

    private void Start()
    {
        PadelPlayer[] agentsInScene = Object.FindObjectsByType<PadelPlayer>(FindObjectsInactive.Include, FindObjectsSortMode.None);

        AgentList = new List<PadelPlayer>(agentsInScene);
        Debug.Log($"Found {AgentList.Count} agents in the scene.");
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

        _previousPos = _initialPos;
        _myZoneIsLeft = _initialPos.x < 0;
        _env = transform.root.GetComponentInChildren<PadelEnvironmentManager>();

        _rb = GetComponent<Rigidbody>();
        _ball.OnBallEvent += OnBallEvent;
        _ballRb = _ball.GetComponent<Rigidbody>();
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
            
            // MovePosition teleports the kinematic body while still respecting solid colliders
            if (_rb != null) _rb.MovePosition(_rb.position + movement);
        }
    }

    public override void OnEpisodeBegin()
    {
        transform.localPosition = _env.Server == this ? ServeSpot : _initialPos;
        _currentCharge = 0f;
        _isCharging = false;

        // Reset the aiming cursor to the center of the opponent's side
        float defaultZ = (team == Team.Home) ? -5f : 5f;
        _currentAimPosition = new Vector3(0f, 1.9f, defaultZ);
        if (_targetCursor != null) _targetCursor.localPosition = _currentAimPosition;

        _prevBallDist = Vector3.Distance(transform.localPosition, _ball.Position);
        _waitingForLanding = false;
    }

    // Home is rotated 180°, so flip x/z for Home: both teams then see the court the same way
    private Vector3 Mirror(Vector3 v) => team == Team.Home ? new Vector3(-v.x, v.y, -v.z) : v;

    public override void CollectObservations(VectorSensor sensor)
    {
        sensor.AddObservation(Mirror(_ball.Position - transform.localPosition)); // where the ball is, relative to me (3)
        sensor.AddObservation(Mirror(_ball.Velocity));                           // ball velocity (3)
        sensor.AddObservation(Mirror(transform.localPosition));                  // my position on the court (3)
        sensor.AddObservation(_currentCharge);                                   // charge (1)
        sensor.AddObservation(_targetCursor != null ? Mirror(_targetCursor.localPosition) : Vector3.zero); // aim (3)
        sensor.AddObservation(Mirror(_initialPos).x > 0 ? 1f : -1f);             // which half is mine (1)
        sensor.AddObservation(IsServing ? 1f : 0f);                              // I have to serve now (1)
    }

    /// <summary>
    /// Working on full dicrete actions logic
    /// </summary>
    /// <param name="actions"> [0] --> X movement (0 = Idle, 1 = Left, 2 = Right),
    ///                        [1] --> Z movement(0 = Idle, 1 = Forward, 2 = Backward),
    ///                        [2] --> Shot type (0 = Normal, 1 = Lob, 2 = Power), 
    ///                        [3] --> Charge state (0 = Release/Idle, 1 = Hold/Charge) </param>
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
        int chargeState = actions.DiscreteActions[3];

        // NEW: Aiming Logic using Continuous Actions
        float aimX = Mathf.Clamp(actions.ContinuousActions[0], -1f, 1f);
        float aimZ = Mathf.Clamp(actions.ContinuousActions[1], -1f, 1f);
        UpdateTargetCursor(aimX, aimZ);

        // Charging
        if(chargeState == 1)
        {
            _isCharging = true;
            _currentCharge += Time.fixedDeltaTime; 
            _currentCharge = Mathf.Clamp(_currentCharge, 0f, _maxCharge);

            if(_shotMeterImage != null)
            {
                _shotMeterImage.fillAmount = _currentCharge / _maxCharge;
            }
        }
        // Release
        else if(_isCharging && chargeState == 0)
        {
            _isCharging = false;
        
            // Pseudo-code: Check if ball is close enough
            if (MyTurn && Vector3.Distance(transform.localPosition, _ball.transform.localPosition) < 2f)//hitRadius value will be assigned
            {
                ExecuteShot(shotType, _currentCharge);
            }
            _currentCharge = 0f;

            if(_shotMeterImage != null)
            {
                _shotMeterImage.fillAmount = 0f;
            }
        }

        // Decrease the movement speed while charging
        float activeSpeed = _isCharging ? _walkSpeed * 0.3f : _walkSpeed;

        MoveAgent(actions.DiscreteActions[0],actions.DiscreteActions[1], activeSpeed);

        if( transform.localPosition.y < -0.5f)
        {
            AddReward(-1f);
            EndEpisode();
        }

        // Reward closing the distance to the ball when it's my turn and the ball is in my half
        float ballDist = Vector3.Distance(transform.localPosition, _ball.Position);
        bool isMyBall = MyTurn && (_ball.Position.x < 0) == _myZoneIsLeft;
        if (isMyBall) AddReward((_prevBallDist - ballDist) * 0.05f);
        _prevBallDist = ballDist;

        // Penalty for every step spent past the centre line (x = 0), in my partner's half
        if ((transform.localPosition.x < 0) != _myZoneIsLeft) AddReward(-0.005f);

    }

    private void UpdateTargetCursor(float aimX, float aimZ)
    {
        if (_targetCursor == null) return;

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
        _currentAimPosition.x = Mathf.Clamp(_currentAimPosition.x, -5f, 5f);

        // 3. Clamp Z to the opponent's exact half of the court
        if (team == Team.Home) 
        {
            // Home team aims at Away side (0 to -9.87m, avoiding the net)
            _currentAimPosition.z = Mathf.Clamp(_currentAimPosition.z, -9.87f, -0.5f); 
        } 
        else 
        {
            // Away team aims at Home side (0 to 9.87m, avoiding the net)
            _currentAimPosition.z = Mathf.Clamp(_currentAimPosition.z, 0.5f, 9.87f); 
        }

        // 4. Apply the position instantly for accurate ML-Agent training
        _targetCursor.localPosition = _currentAimPosition;
    }

    // NEW: Shot Meter Logic
    private void ExecuteShot(int shotType, float chargeAmount)
    {
        float sweetSpotMin = 0.48f;
        float sweetSpotMax = 0.54f;

        float powerMultiplier;
        float inaccuracyRadius;

        if (chargeAmount >= sweetSpotMin && chargeAmount <= sweetSpotMax)
        {
            powerMultiplier = 1.0f;
            inaccuracyRadius = 0.0f;
            AddReward(0.5f); // touching is cheap; landing it on the other side pays (OnBallEvent)
            Debug.Log($"PERFECT TIMING! Green Release (Type {shotType})!");
        }
        else if (chargeAmount > sweetSpotMax)
        {
            powerMultiplier = 1.6f; 
            inaccuracyRadius = 2.5f; 
            AddReward(0.1f);
            Debug.Log($"OVERCHARGED! Late Release (Type {shotType})!");
        }
        else
        {
            float chargeRatio = chargeAmount / sweetSpotMin;
            powerMultiplier = Mathf.Max(0.4f, chargeRatio); 
            inaccuracyRadius = Mathf.Lerp(3.0f, 0.5f, chargeRatio); 
            AddReward(0.1f);
            Debug.Log($"UNDERCHARGED! Early Release (Type {shotType})!");
        }

        // Apply the scatter radius to the current cursor position
        if (_targetCursor != null && _ball != null)
        {
            Vector2 randomOffset = UnityEngine.Random.insideUnitCircle * inaccuracyRadius;
            Vector3 finalTargetPosition = new Vector3(
                _targetCursor.position.x + randomOffset.x,
                _targetCursor.position.y,
                _targetCursor.position.z + randomOffset.y
            );
            Debug.Log($"Shot aimed at {finalTargetPosition} with power {powerMultiplier}");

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
            _ball.Launch(finalVelocity, team);
            _waitingForLanding = true;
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
        int charge = 0;

        if(Keyboard.current != null)
        {
            if(Keyboard.current.aKey.isPressed) moveX = 1; // Left
            if(Keyboard.current.dKey.isPressed) moveX = 2; // Right
            
            if(Keyboard.current.wKey.isPressed) moveZ = 1; // Forward
            if(Keyboard.current.sKey.isPressed) moveZ = 2; // Backward

            if(Keyboard.current.spaceKey.isPressed) charge = 1; // Hold to charge
        }

        discreteActions[0] = moveX;
        discreteActions[1] = moveZ;
        discreteActions[2] = 0; // always shot normal on heuristic mode
        discreteActions[3] = charge;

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
        if (_ball.LastHitterTeam != team) return; // an opponent volleyed it first
        bool landedOnOtherSide = evt == BallEvent.FloorBounce && (team == Team.Home ? pos.z < 0 : pos.z > 0);
        AddReward(landedOnOtherSide ? 1f : -0.5f);
    }

    private void OnCollisionEnter(Collision other)
    {
        var obj = other.gameObject.tag;
        if(obj == "Glass" || obj == "Net" || obj == "Cage")
        {
            Debug.Log($"Collided with {obj}, punishing.");
            AddReward(-1f);
            EndEpisode();
        }
    }
}
