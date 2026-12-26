using System;
using UnityEngine;

// Looks ahead along the ball's path with the same formulas as BallPhysics.FixedUpdate, without moving the real ball.
// If you change a bounce value on the Padel Ball prefab, change it here too.
public struct BallPredictor
{
    [Flags] public enum Contact { None = 0, Floor = 1, Wall = 2, Net = 4, Out = 8, Stopped = 16 }

    private const float Radius = 0.1f, G = 9.81f;
    private const float FloorRestitution = 0.76f, FloorFriction = 0.85f;
    private const float WallRestitution = 0.5f, NetRestitution = 0.1f, MinBounceSpeed = 0.5f;

    public Vector3 Position;
    public bool Flying;
    private Vector3 _origin, _start;
    private float _time;

    public BallPredictor(Vector3 from, Vector3 velocity)
    {
        Position = _origin = from;
        _start = velocity;
        _time = 0f;
        Flying = true;
    }

    public Contact Step(float dt)
    {
        if (!Flying) return Contact.None;
        Contact c = Contact.None;
        Vector3 prev = Position;
        _time += dt;
        Vector3 pos = _origin + _start * _time;
        pos.y -= 0.5f * G * _time * _time;
        Vector3 vel = _start;
        vel.y -= G * _time;

        if (prev.z * pos.z <= 0f && prev.z != pos.z && Mathf.Abs(pos.x) <= Court.HalfWidth)
        {
            float yAtNet = Mathf.Lerp(prev.y, pos.y, prev.z / (prev.z - pos.z));
            if (yAtNet - Radius <= Court.NetTopY)
            {
                pos.z = (prev.z >= 0f ? 1f : -1f) * Radius;
                vel.z *= -NetRestitution;
                vel.x *= 0.5f;
                c |= Contact.Net;
            }
        }
        if (Mathf.Abs(pos.x) + Radius >= Court.HalfWidth && pos.x * vel.x > 0f)
        {
            if (pos.y > Court.WallTopY) return Leave(pos, c);
            pos.x = Mathf.Sign(pos.x) * (Court.HalfWidth - Radius);
            vel.x *= -WallRestitution;
            c |= Contact.Wall;
        }
        if (Mathf.Abs(pos.z) + Radius >= Court.HalfLength && pos.z * vel.z > 0f)
        {
            if (pos.y > Court.WallTopY) return Leave(pos, c);
            pos.z = Mathf.Sign(pos.z) * (Court.HalfLength - Radius);
            vel.z *= -WallRestitution;
            c |= Contact.Wall;
        }
        if (pos.y <= Court.FloorY + Radius && vel.y < 0f)
        {
            pos.y = Court.FloorY + Radius;
            vel = new Vector3(vel.x * FloorFriction, -vel.y * FloorRestitution, vel.z * FloorFriction);
            c |= Contact.Floor;
            if (vel.y < MinBounceSpeed) { Flying = false; c |= Contact.Stopped; }
        }

        Position = pos;
        if (c != Contact.None) { _origin = pos; _start = vel; _time = 0f; }
        return c;
    }

    private Contact Leave(Vector3 pos, Contact c) { Position = pos; Flying = false; return c | Contact.Out; }

    /// True if a shot touches the floor on the given side (+1 / -1) before anything else.
    public static bool LandsOn(Vector3 from, Vector3 velocity, float side, float dt)
    {
        var ball = new BallPredictor(from, velocity);
        for (int i = 0; i < 400; i++)
        {
            Contact c = ball.Step(dt);
            if (c != Contact.None) return c == Contact.Floor && ball.Position.z * side > 0f;
        }
        return false;
    }
}