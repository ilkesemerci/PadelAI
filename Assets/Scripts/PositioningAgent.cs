using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;

/// One of the two learning teammates (Home side, z > 0). It only moves: PositioningDrillManager hits the ball for it.
/// Behavior Parameters: 18 observations, 0 continuous actions, 2 discrete branches (3, 3), like PadelPlayer's movement.
public class PositioningAgent : Agent
{
    [SerializeField] private PositioningDrillManager _drill;

    // Home looks towards -z, so flip x and z: "forward" is always towards the net (same as PadelPlayer)
    private static Vector3 Mirror(Vector3 v) => new Vector3(-v.x, v.y, -v.z);

    public override void CollectObservations(VectorSensor sensor)
    {
        Vector3 me = transform.localPosition;
        BallPhysics ball = _drill.Ball;

        sensor.AddObservation(Mirror(ball.Position - me));              // ball relative to me (3)
        sensor.AddObservation(Mirror(ball.Velocity));                   // ball velocity (3)
        AddFlat(sensor, Mirror(me));                                    // where I am on the court (2)
        AddFlat(sensor, Mirror(_drill.PartnerOf(this) - me));           // my partner (2)

        Vector3 a = Mirror(_drill.Opponent(0) - me), b = Mirror(_drill.Opponent(1) - me);
        AddFlat(sensor, a.x <= b.x ? a : b);                            // opponents, from my left to my right (4)
        AddFlat(sensor, a.x <= b.x ? b : a);

        AddFlat(sensor, Mirror(_drill.PredictLanding() - me));          // next floor contact, ignoring walls and net (2)
        sensor.AddObservation(_drill.BallComingToHome ? 1f : 0f);       // our turn to return the ball (1)
        sensor.AddObservation(_drill.BouncedOnHomeSide ? 1f : 0f);      // it has bounced: a second bounce loses the point (1)
    }

    private static void AddFlat(VectorSensor sensor, Vector3 v) => sensor.AddObservation(new Vector2(v.x, v.z));

    public override void OnActionReceived(ActionBuffers actions)
    {
        if (!_drill.AgentsInControl) return;                            // a scripted baseline is moving the players
        transform.localPosition = PlayerModel.Step(transform.localPosition,
            actions.DiscreteActions[0], actions.DiscreteActions[1], 1f, Time.fixedDeltaTime);
    }
}