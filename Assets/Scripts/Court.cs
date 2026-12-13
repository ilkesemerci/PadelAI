// All padel court sizes in one place (local space of the Training Environment, in metres).
// The walls match the 3D court model; a real court is 20 x 10 m (half sizes 10 and 5).
// To switch to real sizes, scale the model and change only this file.
public static class Court
{
    public const float FloorY       = 1.85f;  // floor height in our scene
    public const float HalfWidth    = 5.2f;   // side walls (matches the 3D model; real court: 5)
    public const float HalfLength   = 9.87f;  // back walls (matches the 3D model; real court: 10)
    public const float ServiceLine  = 6.95f;  // service line, measured from the net (real value)
    public const float NetTopY      = 2.75f;  // 0.90 m above the floor (real: 0.88)
    public const float WallTopY     = 4.9f;   // 3.05 m above the floor (real: 3)
    public const float PlayerMargin = 0.6f;   // player centre to wall (body radius 0.5 + a little room)
    public const float NetGap       = 0.6f;   // player centre to net
}
