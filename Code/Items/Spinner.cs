using Sandbox;

namespace CrysisMount.Items;

/// <summary>
/// Something the level keeps turning, such as a radar dish. The level's own script says which object turns
/// and how fast about each of its axes; this does the turning.
/// </summary>
[Title( "Spinner" ), Category( "Crysis Mount" ), Icon( "autorenew" )]
public sealed class Spinner : Component
{
	/// <summary>Degrees a second about the object's own forward, left and up axes.</summary>
	[Property] public Vector3 Speed { get; set; }

	protected override void OnUpdate()
	{
		// Each player turns it for themselves: it is scenery, and a steady turn needs no sharing.
		float step = Time.Delta;
		var turn = Rotation.FromAxis( Vector3.Up, Speed.z * step )
			* Rotation.FromAxis( Vector3.Left, Speed.y * step )
			* Rotation.FromAxis( Vector3.Forward, Speed.x * step );
		LocalRotation = LocalRotation * turn;
	}
}
