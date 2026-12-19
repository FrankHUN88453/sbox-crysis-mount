using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Levels;

/// <summary>
/// A sound the level plays from its own recordings. As an area's ambience it is heard all over inside the area's
/// outline and fades out over <see cref="Fade"/> outside it. As a spot it plays where it stands. As random sounds it
/// plays one now and then, waiting between <see cref="MinWait"/> and <see cref="MaxWait"/> seconds.
/// </summary>
[Title( "Level Sound" ), Category( "Crysis Mount" ), Icon( "volume_up" )]
public sealed class LevelSound : Component
{
	public enum SoundKind { Ambience, Spot, Random }

	[Property] public SoundKind Kind { get; set; }

	/// <summary>The recording, as a mount path.</summary>
	[Property] public string File { get; set; } = "";

	/// <summary>
	/// All the recordings the game's event may play, one picked each time (the birds and gulls of a beach, each call a
	/// different one). Empty for just <see cref="File"/>.
	/// </summary>
	[Property] public List<string> Files { get; set; } = new();

	string Pick() => Files is { Count: > 0 } ? Files[Random.Shared.Next( Files.Count )] : File;

	/// <summary>The area's outline about this object, flat; empty for a spot.</summary>
	[Property] public List<Vector3> Outline { get; set; } = new();

	/// <summary>How far outside the outline (or from the spot) it can be heard, in inches.</summary>
	[Property] public float Fade { get; set; } = 800f;

	[Property] public float Volume { get; set; } = 0.6f;

	[Property] public float MinWait { get; set; } = 5f;
	[Property] public float MaxWait { get; set; } = 15f;

	SoundHandle _playing;
	float _level;
	TimeUntil _next;
	TimeSince _checked;
	float _wanted;

	protected override void OnStart()
	{
		_next = Random.Shared.Float( MinWait, MaxWait );
	}

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer || ( string.IsNullOrEmpty( File ) && Files is not { Count: > 0 } ) ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		if ( _checked > 0.25f )
		{
			_checked = 0f;
			float away = Distance( camera.WorldPosition );
			_wanted = Math.Clamp( 1f - away / MathF.Max( Fade, 1f ), 0f, 1f );
		}

		if ( Kind == SoundKind.Random )
		{
			if ( _wanted <= 0f || !_next ) return;
			_next = Random.Shared.Float( MinWait, MathF.Max( MinWait, MaxWait ) );
			var file = SoundFile.Load( Pick() );
			if ( !file.IsValid() ) return;
			var once = Sound.PlayFile( file, Volume * _wanted, Random.Shared.Float( 0.95f, 1.05f ) );
			if ( once.IsValid() ) once.Position = WorldPosition;
			return;
		}

		_level = _level.LerpTo( _wanted, Math.Min( 1f, Time.Delta * 2f ) );
		if ( _level < 0.01f )
		{
			if ( _playing.IsValid() ) _playing.Stop( 0.5f );
			return;
		}

		// The recordings aren't marked to repeat, so each is started again whenever it runs out.
		if ( !_playing.IsValid() || _playing.IsStopped )
		{
			var file = SoundFile.Load( Pick() );
			if ( !file.IsValid() ) return;
			_playing = Sound.PlayFile( file, _level * Volume, 1f );
			if ( !_playing.IsValid() ) return;
			if ( Kind == SoundKind.Ambience ) _playing.ListenLocal = true;
			else _playing.Position = WorldPosition;
		}

		_playing.Volume = _level * Volume;
	}

	/// <summary>How far a point is from the area, flat; nothing inside it. From a spot, simply how far.</summary>
	float Distance( Vector3 point )
	{
		if ( Outline.Count < 3 ) return point.Distance( WorldPosition );

		var local = WorldTransform.PointToLocal( point );
		bool inside = false;
		float nearest = float.MaxValue;
		for ( int i = 0, j = Outline.Count - 1; i < Outline.Count; j = i++ )
		{
			var a = Outline[i]; var b = Outline[j];
			if ( ( a.y > local.y ) != ( b.y > local.y ) && local.x < ( b.x - a.x ) * ( local.y - a.y ) / ( b.y - a.y ) + a.x ) inside = !inside;

			var edge = new Vector2( b.x - a.x, b.y - a.y );
			var to = new Vector2( local.x - a.x, local.y - a.y );
			float t = Math.Clamp( Vector2.Dot( to, edge ) / MathF.Max( edge.LengthSquared, 0.001f ), 0f, 1f );
			nearest = MathF.Min( nearest, ( to - edge * t ).Length );
		}

		return inside ? 0f : nearest;
	}

	protected override void OnDisabled()
	{
		if ( _playing.IsValid() ) _playing.Stop( 0.2f );
	}
}
