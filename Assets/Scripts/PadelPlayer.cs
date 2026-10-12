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
    [SerializeField] private BallMovement _ball;
    [SerializeField] private CapsuleCollider _collider;
    [SerializeField] private Transform _net;

    [Header("Movement Settings")]
    [SerializeField] private float _walkSpeed = 10f;
    [SerializeField] private float _runSpeed = 15f;
    [SerializeField] private float _lateralWalkSpeed = 5f;
    [SerializeField] private float _lateralRunSpeed = 10f;

    private Vector3 _agentOnePosition = new Vector3(2.5f,2.9f,6f);
    private Vector3 _agentTwoPosition = new Vector3(-2.5f,2.9f,6f);
    private Vector3 _agentThreePosition = new Vector3(2.5f,2.9f,-6f);
    private Vector3 _agentFourPosition = new Vector3(-2.5f,2.9f,-6f);

    private Rigidbody _rb;
    private Vector3 _initialPos;
    private Vector3 _previousPos;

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
        }
        else
        {
            team = Team.Away;
            _initialPos = isFirstPlayer ? _agentThreePosition : _agentFourPosition;
        }

        _previousPos = _initialPos;

        _rb = GetComponent<Rigidbody>();
        // Configure the rb settings after

    }

    public void MoveAgent(ActionBuffers act)
    {
        var dirToGo = Vector3.zero;
        var rotateDir = Vector3.zero;

        // Taking inputs from buffers
        var forwardAxis = Mathf.Clamp(act.ContinuousActions[0],-1f,1f);
        var rightAxis = Mathf.Clamp(act.ContinuousActions[1],-1f,1f);
        var rotateAxis = Mathf.Clamp(act.ContinuousActions[2],-1f,1f);

        switch (forwardAxis)
        {
            case >0:
                dirToGo = transform.forward * _walkSpeed;
                break;
            case <0:
                dirToGo = transform.forward * -_walkSpeed;
                break;
        }

        switch (rightAxis)
        {
            case >0:
                dirToGo = transform.right * _lateralWalkSpeed;
                break;
            case <0:
                dirToGo = transform.right * -_lateralWalkSpeed;
                break;
        }

        switch (rotateAxis)
        {
            case >0:
                rotateDir = transform.up * -1f;
                break;
            case <0:
                rotateDir = transform.up * 1f;
                break;
        }

        transform.Rotate(rotateDir, Time.deltaTime * 100f);
        if(_rb != null) _rb.AddForce(dirToGo / 8, ForceMode.VelocityChange);
    }

    public override void OnEpisodeBegin()
    {
        if(_rb != null) _rb.linearVelocity = Vector3.zero;
        transform.localPosition = _initialPos;

        Debug.Log("Episode Began!");
    }

    public override void CollectObservations(VectorSensor sensor)
    {
        // observes the agent's velocity (3 floats) --> (x,y,z)
        sensor.AddObservation(_rb.linearVelocity);

        // observes the agent's local position (3 floats) --> (x,y,z)
        sensor.AddObservation(transform.localPosition);

        // observes the ball's local position (3 floats) --> (x,y,z)
        sensor.AddObservation(_ball.transform.localPosition);
    }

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

        MoveAgent(actions);

        if( transform.localPosition.y < -0.5f)
        {
            AddReward(-1f);
            EndEpisode();
        }

        // Checking net position
        float distToNet = Mathf.Abs(transform.localPosition.z - _net.localPosition.z);
        if(distToNet < 2.2f || distToNet > 3f)
        {
            AddReward(-0.1f);
        }
        else
        {
            AddReward(0.3f);
        }

        if(Mathf.Abs(transform.localPosition.x - _initialPos.x) > 2) AddReward(-0.2f);

        

        _previousPos = transform.position;

    }

    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var continuousActions = actionsOut.ContinuousActions;

        float moveX = 0f;
        float moveZ = 0f;
        float rot = 0f;

        if(Keyboard.current != null)
        {
            if(Keyboard.current.wKey.isPressed) moveZ = -1f;
            if(Keyboard.current.sKey.isPressed) moveZ = 1f;
            if(Keyboard.current.dKey.isPressed) moveX = 1f;
            if(Keyboard.current.aKey.isPressed) moveX = -1f;
            if(Keyboard.current.lKey.isPressed) rot = 1f;
            if(Keyboard.current.kKey.isPressed) rot = -1f;
        }

        continuousActions[0] = moveZ;
        continuousActions[1] = moveX;
        continuousActions[2] = rot;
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
