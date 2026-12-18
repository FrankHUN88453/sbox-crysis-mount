using System;
using Sandbox;

namespace CrysisMount.Suit;

/// <summary>
/// The game's own first person camera while the suit is worn. CryEngine's cl_fov is the vertical field of view, 60
/// degrees on the PC (Engine/Config/console.cfg lowers it to 55 only for the consoles, and the Remastered's menus
/// offer no setting for it); r_DrawNearFoV, the view the hands and guns are drawn with, is the same 60. The eye is
/// where scripts/entities/actor/player.lua puts it for each stance: 1.625 m up and 0.15 m ahead of the feet
/// standing, 1.0 m up and 0.1 m ahead crouching.
/// </summary>
public sealed partial class ExoSuit : ICameraModifier
{
	public const float GameFieldOfView = 60f;
	const float StandEye = 1.625f, StandAhead = 0.15f, CrouchEye = 1.0f, CrouchAhead = 0.1f;

	/// <summary>Use the game's own field of view and eye while the suit is worn.</summary>
	[ConVar( "crysis_camera", Help = "Use Crysis' own field of view (60 vertical) and eye position while wearing the suit." )]
	public static bool GameCamera { get; set; } = true;

	// After the sandbox player's view pass (50), which sets the preferred field of view, before vehicles' (100).
	int ICameraModifier.CameraOrder => 60;

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( !GameCamera || IsProxy || Scene.Camera != camera || !_player.IsValid() || _player.ThirdPerson ) return;

		camera.FovAxis = CameraComponent.Axis.Vertical;
		view.FieldOfView = GameFieldOfView;

		// The eye only on foot, where the view is still the player's own: not on a ladder, swimming, flying or seated.
		if ( _player.Mode is null || !_player.Mode.GetType().Name.Contains( "Walk" ) ) return;
		if ( view.Position.Distance( _player.EyePosition ) > 24f ) return;

		// Between the stances as the sandbox's own crouch goes down and up.
		float span = _player.BodyHeight - _player.DuckedHeight;
		float standing = span > 0.01f ? Math.Clamp( ( _player.CurrentHeight - _player.DuckedHeight ) / span, 0f, 1f ) : 1f;
		float up = MathX.Lerp( CrouchEye, StandEye, standing ) * GameMount.Scale;
		float ahead = MathX.Lerp( CrouchAhead, StandAhead, standing ) * GameMount.Scale;

		var facing = Rotation.FromYaw( _player.EyeAngles.yaw );
		var eye = _player.WorldPosition + Vector3.Up * up + facing.Forward * ahead;

		// With the suit's body on, the eye goes where the game's aim pose bends the head: out over the legs looking down.
		if ( _suitBodyRenderer.IsValid() ) eye += _suitBodyRenderer.WorldRotation * HeadLean;

		// Kept on this side of a wall the eye would otherwise reach into.
		var from = _player.WorldPosition + Vector3.Up * up;
		var tr = Scene.Trace.Ray( from, eye ).Radius( 2f ).IgnoreGameObjectHierarchy( _player.GameObject ).WithoutTags( "trigger", "viewmodel" ).Run();
		view.Position = tr.Hit ? tr.EndPosition : eye;
	}
}
