using System;
using Sandbox;
using CrysisMount.Hud;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The game's readout of where a hit came from (libs/ui/hud_damage.gfx): a band along the edge of the screen on
	/// the side of the shooter, north, south, west or east of the view.
	/// </summary>
	const string HitEdgesFile = "libs/ui/hud_damage.gfx";

	static readonly string[] HitEdges = { "DamageNorth", "DamageEast", "DamageSouth", "DamageWest" };

	MovieScreen _hitEdges;
	RealTimeSince _sinceHitShown = 100f;

	/// <summary>
	/// The wearer was hit from <paramref name="from"/>: the side it came from lights up in the game's edge readout and
	/// in the marks round the game's crosshair. Front, right, back and left are the game's directions 1 to 4; a hit
	/// from slantwise lights both sides it lies between.
	/// </summary>
	void ShowHitFrom( Vector3 from )
	{
		if ( IsProxy || from == Vector3.Zero ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		// A blast at the wearer's feet has no side to show.
		var toward = ( from - camera.WorldPosition ).WithZ( 0f );
		if ( toward.Length < 8f ) return;
		toward = toward.Normal;

		var forward = camera.WorldRotation.Forward.WithZ( 0f ).Normal;
		var right = camera.WorldRotation.Right.WithZ( 0f ).Normal;
		float ahead = toward.Dot( forward ), aside = toward.Dot( right );

		if ( ahead > 0.35f ) LightHitSide( 1 );
		else if ( ahead < -0.35f ) LightHitSide( 3 );
		if ( aside > 0.35f ) LightHitSide( 2 );
		else if ( aside < -0.35f ) LightHitSide( 4 );
	}

	/// <summary>Light one side, 1 to 4 (front, right, back, left), as the game's readouts play it.</summary>
	void LightHitSide( int side )
	{
		Weapons.MountedWeapon.ShowHitSide( side );

		if ( OpenHitEdges() is not { } screen ) return;
		var edge = screen.Root.Find( HitEdges[side - 1] );
		if ( edge?.Clip is null ) return;

		// The band shows from its second frame and plays on to its last, where it puts itself away again.
		edge.Hidden = false;
		edge.Clip.Goto( 1 );
		edge.Clip.Playing = true;
		screen.Touch();
		_sinceHitShown = 0f;
	}

	MovieScreen OpenHitEdges()
	{
		if ( _hitEdges is not null ) return _hitEdges;
		_hitEdges = MovieScreen.Open( HitEdgesFile );
		if ( _hitEdges is null ) return null;

		// The bands are soft, so they are painted at half the screen's detail.
		_hitEdges.Detail = 0.5f;

		// The movie's first frame puts every band away until the game lights one.
		foreach ( var name in HitEdges )
			if ( _hitEdges.Root.Find( name ) is { } edge ) edge.Hidden = true;
		return _hitEdges;
	}

	/// <summary>Lay the game's edge readout on the screen while any side of it is lit.</summary>
	void DrawHitEdges()
	{
		if ( _hitEdges is null || _sinceHitShown > 3f ) return;
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;

		bool lit = false;
		foreach ( var name in HitEdges )
		{
			if ( _hitEdges.Root.Find( name ) is not { } edge || edge.Hidden || edge.Clip is null ) continue;
			// A band that has played to its last frame puts itself away, as the movie's own last frame does.
			if ( !edge.Clip.Playing && edge.Clip.Frame >= edge.Clip.Definition.Frames.Count - 1 )
			{
				edge.Hidden = true;
				_hitEdges.Touch();
				continue;
			}
			lit = true;
		}
		if ( !lit ) return;

		// The bands sit on the edges of the game's 1024 by 768 stage, so the stage is stretched to the whole screen.
		_hitEdges.Draw( camera.Hud, new Rect( 0f, 0f, 1024f, 768f ), new Rect( 0f, 0f, Screen.Width, Screen.Height ) );
	}
}
