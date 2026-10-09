using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using System.Collections.Generic;
using Unity.VisualScripting;
using Unity.MLAgents.Policies;
using Unity.IO.LowLevel.Unsafe;
using UnityEngine.InputSystem;

// Configure the Teams
public enum Team
{
    Home = 0,
    Away = 1
}

public class PadelPlayer : Agent
{
    //[SerializeField] private List<Agent> AgentList = new List<Agent>();
    //private SimpleMultiAgentGroup _agentGroup;

    public Team team;


    [Header("Movement Settings")]
    [SerializeField] private float _walkSpeed = 10f;
    [SerializeField] private float _runSpeed = 15f;
    [SerializeField] private float _lateralWalkSpeed = 5f;
    [SerializeField] private float _lateralRunSpeed = 10f;

    private Rigidbody _rb;
    private Vector3 _initialPos;
    private Vector3 _previousPos;

    private BehaviorParameters _behaviorParameters;

    public override void Initialize()
    {
         // created new group
        //_agentGroup = new SimpleMultiAgentGroup();

        _behaviorParameters = GetComponent<BehaviorParameters>();

        // Check the agent's team, and assign its values ( team positions will be added )
        if(_behaviorParameters.TeamId == (int)Team.Home)
        {
            team = Team.Home;
            _initialPos = new Vector3(2.5f,2.9f,6f); // will be converted to a variable instead of hard coding
        }
        else
        {
            team = Team.Away;
            _initialPos = new Vector3(2.5f,2.9f,-6f);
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
        if(_rb != null) _rb.AddForce(dirToGo , ForceMode.VelocityChange);
    }

    public override void OnEpisodeBegin()
    {
        // assign agents to the group
        //foreach(var agent in AgentList)
        //{
        //    _agentGroup.RegisterAgent(agent);
        //}

        if(_rb != null) _rb.linearVelocity = Vector3.zero;
        transform.localPosition = _initialPos;

        if(_rb == null) Debug.Log("RB IS NULLLLL");
        Debug.Log("Episode Began!");

    }

    public override void CollectObservations(VectorSensor sensor)
    {
        Debug.Log("I've tried to make observations");

        sensor.AddObservation(transform.rotation.eulerAngles);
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

        float zInput = Mathf.Clamp(actions.ContinuousActions[0], -1f , 1f ); 
        float xInput = Mathf.Clamp(actions.ContinuousActions[1], -1f , 1f ); 
        Vector3 move = new Vector3(xInput,0f,zInput);

        float rotInput = Mathf.Clamp(actions.ContinuousActions[2], -1f, 1f);
        transform.Rotate(transform.up * rotInput, Time.deltaTime * 100f);


        _rb.AddForce( move * _walkSpeed / 10, ForceMode.VelocityChange );  
        
        if(Vector3.Distance(_previousPos, transform.position) < 1)
        {
            AddReward(-0.1f);
        }

        if( transform.localPosition.y < -0.5f)
        {
            AddReward(-1f);
            EndEpisode();
        }

        _previousPos = transform.position;

        Debug.Log("Actions Received");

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

}
