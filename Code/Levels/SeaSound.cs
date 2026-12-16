using System;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// The sound of the sea, from the level's own recordings: louder the closer the listener is to the water's height,
/// and gone up in the hills.
/// </summary>
[Title( "Sea Sound" ), Category( "Crysis Mount" ), Icon( "waves" )]
public sealed class SeaSound : Component
{
	/// <summary>A recording of the shore, played over and over.</summary>
	[Property] public string Shore { get; set; } = "";

	/// <summary>How far above the water the sea can still be heard, in units.</summary>
	[Property] public float Reach { get; set; } = 1400f;

	SoundHandle _playing;
	float _volume;

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer || string.IsNullOrEmpty( Shore ) ) return;

		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		float above = camera.WorldPosition.z - WorldPosition.z;
		float wanted = above < -40f ? 0.15f : Math.Clamp( 1f - above / Reach, 0f, 1f ) * 0.55f;
		_volume = _volume.LerpTo( wanted, Math.Min( 1f, Time.Delta * 2f ) );

		if ( _volume < 0.01f )
		{
			if ( _playing.IsValid() ) _playing.Stop( 0.5f );
			return;
		}

		// The recording isn't marked to repeat, so it is started again whenever it runs out.
		if ( !_playing.IsValid() || _playing.IsStopped )
		{
			var file = SoundFile.Load( Shore );
			if ( !file.IsValid() ) return;
			_playing = Sound.PlayFile( file, _volume, 1f );
			if ( _playing.IsValid() ) _playing.ListenLocal = true;
		}

		if ( _playing.IsValid() ) _playing.Volume = _volume;
	}

	protected override void OnDisabled()
	{
		if ( _playing.IsValid() ) _playing.Stop( 0.2f );
	}
}
