using UnityEngine;

// The shot mechanics (power window, scatter, arc height) in one place, so the serve drill and PadelPlayer agree.
// Pure functions: no rewards, no state.
public static class ShotModel
{
    public const float MaxCharge    = 0.6f;    // power action -1..1 maps to a charge of 0..MaxCharge
    public const float SweetSpotMin = 0.40f;   // charge inside [min, max]: exact shot, no scatter
    public const float SweetSpotMax = 0.56f;

    public struct Shot
    {
        public Vector3 Velocity;       // give this to BallPhysics.Launch
        public float Scatter;          // radius (m) of the random offset on the target
        public float PowerMultiplier;
        public bool Perfect;           // inside the sweet spot
    }

    public static float ChargeFromAction(float action) => (Mathf.Clamp(action, -1f, 1f) + 1f) * 0.5f * MaxCharge;

    // 0 = normal, 1 = lob, 2 = power
    public static float ArcHeight(int shotType) => shotType == 1 ? 4.5f : shotType == 2 ? 0.9f : 1.5f;

    public static Shot Compute(BallPhysics ball, Vector3 from, Vector3 aim, int shotType, float charge)
    {
        float multiplier, scatter;
        if (charge >= SweetSpotMin && charge <= SweetSpotMax) { multiplier = 1f; scatter = 0f; }
        else if (charge > SweetSpotMax) { multiplier = 1.6f; scatter = 2.5f; }
        else
        {
            float ratio = charge / SweetSpotMin;
            multiplier = Mathf.Max(0.4f, ratio);
            scatter = Mathf.Lerp(3.0f, 0.5f, ratio);
        }

        Vector2 offset = Random.insideUnitCircle * scatter;
        Vector3 ideal = ball.VelocityToLandAt(from, aim.x + offset.x, aim.z + offset.y, ArcHeight(shotType));
        return new Shot { Velocity = ideal * multiplier, Scatter = scatter, PowerMultiplier = multiplier, Perfect = scatter == 0f };
    }
}