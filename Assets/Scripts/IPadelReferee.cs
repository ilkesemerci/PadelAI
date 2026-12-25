using System.Collections.Generic;
using UnityEngine;

// What a PadelPlayer needs from whoever runs its court: the full-game PadelEnvironmentManager or a drill manager.
public interface IPadelReferee
{
    PadelPlayer Server { get; }                         // who must serve now (null = nobody, e.g. a scripted serve)
    bool JudgesLandings { get; }                        // true: the referee rewards where shots land, PadelPlayer doesn't
    void RecordHit(PadelPlayer hitter, bool perfect);
    void RecordCollision();
    void Log(string message);
    IEnumerable<OtherPlayer> OthersOf(PadelPlayer me);  // exactly 3: everyone on court except me
}

public readonly struct OtherPlayer
{
    public readonly Team team;
    public readonly Vector3 localPosition;
    public OtherPlayer(Team team, Vector3 localPosition) { this.team = team; this.localPosition = localPosition; }
}