using UnityEngine;

// How a player's body works (speed, hitting reach, movement rules) in one place, so the full game and all drills agree.
public static class PlayerModel
{
    public const float WalkSpeed  = 5f;     // m/s towards the net
    public const float HitReach   = 1.3f;   // m from the player's centre to the ball (arm + racket)
    public const float SlowFactor = 0.6f;   // sideways or backwards; both at once: 0.6 x 0.6

    /// One physics step of movement, same rules as PadelPlayer.MoveAgent.
    /// side: +1 = Home (z > 0), -1 = Away. moveX: 0 none, 1 left, 2 right. moveZ: 0 none, 1 forward, 2 backward.
    public static Vector3 Step(Vector3 pos, int moveX, int moveZ, float side, float dt)
    {
        if (moveX == 0 && moveZ == 0) return pos;
        float dx = moveX == 1 ? side : moveX == 2 ? -side : 0f;     // Home looks towards -z, so its left is +x
        float dz = moveZ == 1 ? -side : moveZ == 2 ? side : 0f;

        float speed = WalkSpeed;
        if (moveX != 0) speed *= SlowFactor;
        if (moveZ == 2) speed *= SlowFactor;

        Vector3 next = pos + new Vector3(dx, 0f, dz).normalized * (speed * dt);
        next.x = Mathf.Clamp(next.x, -(Court.HalfWidth - Court.PlayerMargin), Court.HalfWidth - Court.PlayerMargin);
        next.z = side * Mathf.Clamp(next.z * side, Court.NetGap, Court.HalfLength - Court.PlayerMargin);
        return next;
    }

    /// Seconds needed to walk from one spot to another with the rules above (diagonal first, then straight).
    public static float TravelTime(Vector3 from, float x, float z, float side)
    {
        float dx = Mathf.Abs(x - from.x);
        float dz = (z - from.z) * side;                             // > 0 = backwards
        float zSpeed = dz > 0f ? WalkSpeed * SlowFactor : WalkSpeed;
        float diagonal = (dz > 0f ? WalkSpeed * SlowFactor * SlowFactor : WalkSpeed * SlowFactor) * 0.7071f;
        dz = Mathf.Abs(dz);
        float both = Mathf.Min(dx, dz);
        return both / diagonal + (dx - both) / (WalkSpeed * SlowFactor) + (dz - both) / zSpeed;
    }
}