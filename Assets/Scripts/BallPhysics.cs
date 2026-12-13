using UnityEngine;
using System;
using System.Collections.Generic;

public enum BallEvent{FloorBounce, WallBounce, NetHit, Out, Stopped}

public class BallPhysics : MonoBehaviour
{
    // Court sizes come from Court.cs, so the ball, the rules and the players use the same numbers
    private float _floorY     => Court.FloorY;      // height of the court floor
    private float _halfWidth  => Court.HalfWidth;   // side walls at x = ±halfWidth
    private float _halfLength => Court.HalfLength;  // back walls at z = ±halfLength
    private float _wallTopY   => Court.WallTopY;    // above this height the ball leaves the court
    private float _netTopY    => Court.NetTopY;     // top of the net; the net is the plane z = 0

    [Header("Ball")]
    [SerializeField] private float _radius = 0.1f;
    [SerializeField] private float _gravity = -9.81f;

    [Header("Bounce")]
    [SerializeField] private float _floorRestitution = 0.76f; // share of vertical speed kept after a floor bounce
    [SerializeField] private float _floorFriction = 0.85f;    // share of horizontal speed kept after a floor bounce
    [SerializeField] private float _wallRestitution = 0.5f;   // share of speed into the wall kept after a wall bounce
    [SerializeField] private float _netRestitution = 0.1f;    // the net absorbs almost everything
    [SerializeField] private float _minBounceSpeed = 0.5f;    // below this upward speed the ball stops

    // Other scripts (referee, agents, tests) subscribe to this to hear what happened
    public event Action<BallEvent, Vector3> OnBallEvent;

    public Team? LastHitterTeam {get; private set;}

    public bool InFlight { get; private set; }
    public Vector3 Velocity { get; private set; }
    public Vector3 Position => transform.localPosition;
    public float FloorY => _floorY;
    public float HalfWidth => _halfWidth;
    public float HalfLength => _halfLength;

    private Vector3 _origin;          // where the current arc started (last launch or bounce point)
    private Vector3 _startVelocity;   // velocity at the start of the current arc
    private float _time;              // seconds since the current arc started
    
    private readonly List<(BallEvent, Vector3)> _pendingEvents = new List<(BallEvent, Vector3)>();

    /// Put the ball somewhere and freeze it (e.g. before a serve).
    public void PlaceAt(Vector3 localPosition)
    {
        transform.localPosition = localPosition;
        Velocity = Vector3.zero;
        InFlight = false;
        LastHitterTeam = null;
    }

    public void Launch(Vector3 velocity, Team hitterTeam)
    {
        LastHitterTeam = hitterTeam;
        StartArc(transform.localPosition, velocity);
        InFlight = true;
    }

    /// Velocity needed to go from 'from', peak at 'apexAboveFloor' metres over the floor,
    /// and land exactly at (targetX, targetZ).
    public Vector3 VelocityToLandAt(Vector3 from, float targetX, float targetZ, float apexAboveFloor)
    {
        float g = Mathf.Abs(_gravity);
        float contactY = _floorY + _radius;                               // ball centre height when touching the floor
        float apexY = Mathf.Max(_floorY + apexAboveFloor, from.y);        // can't peak below where it starts

        float vy = Mathf.Sqrt(2f * g * (apexY - from.y));                 // speed to rise exactly to the apex
        float timeUp = vy / g;                                            // time to reach the apex
        float timeDown = Mathf.Sqrt(2f * (apexY - contactY) / g);         // time to fall from apex to floor
        float flightTime = timeUp + timeDown;

        return new Vector3((targetX - from.x) / flightTime, vy, (targetZ - from.z) / flightTime);
    }

    private void StartArc(Vector3 from, Vector3 velocity)
    {
        _origin = from;
        _startVelocity = velocity;
        _time = 0f;
        Velocity = velocity;
        transform.localPosition = from;
    }

    void FixedUpdate()
    {
        if (!InFlight) return;

        Vector3 prev = transform.localPosition;

        // 1) Where the ball is now on its current arc (exact formula, no accumulated error)
        _time += Time.fixedDeltaTime;
        Vector3 pos = _origin + _startVelocity * _time;
        pos.y += 0.5f * _gravity * _time * _time;
        Vector3 vel = _startVelocity;
        vel.y += _gravity * _time;

        bool bounced = false;

        // 2) Net: did the ball CROSS z = 0 during this step, below the net top?
        if (prev.z * pos.z <= 0f && prev.z != pos.z && Mathf.Abs(pos.x) <= _halfWidth)
        {
            float f = prev.z / (prev.z - pos.z);                  // how far along the step it crossed
            float yAtNet = Mathf.Lerp(prev.y, pos.y, f);
            if (yAtNet - _radius <= _netTopY)
            {
                pos.z = (prev.z >= 0f ? 1f : -1f) * _radius;      // push it back to the side it came from
                vel.z = -vel.z * _netRestitution;
                vel.x *= 0.5f;
                bounced = true;
                _pendingEvents.Add((BallEvent.NetHit, pos));
            }
        }

        // 3) Side walls (x)
        if (Mathf.Abs(pos.x) + _radius >= _halfWidth && pos.x * vel.x > 0f)
        {
            if (pos.y > _wallTopY) { GoOut(pos); return; }
            pos.x = Mathf.Sign(pos.x) * (_halfWidth - _radius);
            vel.x = -vel.x * _wallRestitution;
            bounced = true;
            _pendingEvents.Add((BallEvent.WallBounce, pos));
        }

        // 4) Back walls (z)
        if (Mathf.Abs(pos.z) + _radius >= _halfLength && pos.z * vel.z > 0f)
        {
            if (pos.y > _wallTopY) { GoOut(pos); return; }
            pos.z = Mathf.Sign(pos.z) * (_halfLength - _radius);
            vel.z = -vel.z * _wallRestitution;
            bounced = true;
            _pendingEvents.Add((BallEvent.WallBounce, pos));
        }

        // 5) Floor
        float contactY = _floorY + _radius;
        if (pos.y <= contactY && vel.y < 0f)
        {
            pos.y = contactY;
            vel.y = -vel.y * _floorRestitution;
            vel.x *= _floorFriction;
            vel.z *= _floorFriction;
            bounced = true;
            _pendingEvents.Add((BallEvent.FloorBounce, pos));

            if (vel.y < _minBounceSpeed)          // too weak to bounce again: the ball stops
            {
                transform.localPosition = pos;
                Velocity = Vector3.zero;
                InFlight = false;
                _pendingEvents.Add((BallEvent.Stopped, pos));
                FlushEvents();
                return;
            }
        }

        // 6) Safety net: fell below the court somehow
        if (pos.y < _floorY - 1f) { GoOut(pos); return; }

        // 7) Apply: a bounce starts a NEW arc from the contact point; otherwise just move
        if (bounced) StartArc(pos, vel);
        else
        {
            transform.localPosition = pos;
            Velocity = vel;
        }

        FlushEvents();
    }

    private void GoOut(Vector3 pos)
    {
        transform.localPosition = pos;
        Velocity = Vector3.zero;
        InFlight = false;
        _pendingEvents.Add((BallEvent.Out, pos));
        FlushEvents();
    }

    // Events are sent AFTER the ball's state is updated, so listeners see a consistent ball
    private void FlushEvents()
    {
        foreach (var (evt, p) in _pendingEvents) OnBallEvent?.Invoke(evt, p);
        _pendingEvents.Clear();
    }

    // Draws the court limits in the Scene view so you can line them up with the real court
    void OnDrawGizmos()
    {
        if (transform.parent != null) Gizmos.matrix = transform.parent.localToWorldMatrix;

        float h = _wallTopY - _floorY;
        Gizmos.color = Color.green;   // floor + walls
        Gizmos.DrawWireCube(new Vector3(0f, _floorY + h / 2f, 0f), new Vector3(2f * _halfWidth, h, 2f * _halfLength));

        Gizmos.color = Color.red;     // net top
        Gizmos.DrawLine(new Vector3(-_halfWidth, _netTopY, 0f), new Vector3(_halfWidth, _netTopY, 0f));
        Gizmos.DrawLine(new Vector3(-_halfWidth, _floorY, 0f), new Vector3(-_halfWidth, _netTopY, 0f));
        Gizmos.DrawLine(new Vector3(_halfWidth, _floorY, 0f), new Vector3(_halfWidth, _netTopY, 0f));
    }
}

