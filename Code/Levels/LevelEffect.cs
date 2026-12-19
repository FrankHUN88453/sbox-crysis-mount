using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// One of the level's own particle effects (a waterfall's spray, smoke from a chimney, a blinking runway lamp),
/// played from the game's files for as long as someone is near enough to see it.
/// </summary>
[Title( "Level Effect" ), Category( "Crysis Mount" ), Icon( "auto_awesome" )]
public sealed class LevelEffect : Component
{
	/// <summary>The effect's name as the game's scripts use it, e.g. "water.waterfall.mist".</summary>
	[Property] public string Effect { get; set; } = "";

	[Property] public float Scale { get; set; } = 1f;

	/// <summary>Beyond this many inches from the camera it is not played.</summary>
	[Property] public float Reach { get; set; } = 6000f;

	GameObject _playing;
	TimeSince _checked;

	protected override void OnUpdate()
	{
		if ( _checked < 0.5f ) return;
		_checked = 0f;

		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		bool near = camera.WorldPosition.DistanceSquared( WorldPosition ) < Reach * Reach;
		if ( near && !_playing.IsValid() )
			_playing = Effects.EffectPlayer.Play( Effect, WorldPosition, WorldRotation, GameObject, longest: 1e9f, scale: Scale, sustain: 1e9f, forever: true );
		else if ( !near && _playing.IsValid() )
		{
			_playing.Destroy();
			_playing = null;
		}
	}

	protected override void OnDisabled()
	{
		if ( _playing.IsValid() ) _playing.Destroy();
		_playing = null;
	}
}
