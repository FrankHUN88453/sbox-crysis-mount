using System;
using Sandbox;

namespace CrysisMount.Items;

/// <summary>
/// A door the level places, such as a cupboard's or a fridge's: it swings about its own hinge, which the game
/// puts at the model's origin, by the angle the level gives, away from whoever opens it. Its sounds are the game's own.
/// </summary>
[Title( "Hinged Door" ), Category( "Crysis Mount" ), Icon( "door_front" )]
public sealed class HingedDoor : Component, Component.IPressable
{
	/// <summary>How far it opens, in degrees.</summary>
	[Property] public float Range { get; set; } = 90f;

	/// <summary>Seconds a full swing takes.</summary>
	[Property] public float SwingTime { get; set; } = 0.8f;

	/// <summary>The game's sound events for opening, closing and for a locked door.</summary>
	[Property] public string OpenSound { get; set; } = "";
	[Property] public string CloseSound { get; set; } = "";

	/// <summary>Which way it stands open: 1 or -1, 0 shut.</summary>
	[Sync] public float Side { get; set; }

	Rotation _shut;
	float _angle;

	protected override void OnStart()
	{
		_shut = LocalRotation;
	}

	protected override void OnUpdate()
	{
		float goal = Side * Range;
		float rate = Range / MathF.Max( SwingTime, 0.05f );
		_angle = _angle < goal ? MathF.Min( _angle + rate * Time.Delta, goal ) : MathF.Max( _angle - rate * Time.Delta, goal );
		LocalRotation = _shut * Rotation.FromAxis( Vector3.Up, _angle );
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e ) =>
		new IPressable.Tooltip( Side == 0f ? "Open" : "Close", "door_front", null );

	bool IPressable.CanPress( IPressable.Event e ) => true;

	bool IPressable.Press( IPressable.Event e )
	{
		// It swings away from whoever opens it.
		var from = e.Source.IsValid() ? e.Source.WorldPosition : WorldPosition;
		var local = WorldTransform.PointToLocal( from );
		Toggle( local.y >= 0f ? -1f : 1f );
		return true;
	}

	[Rpc.Host]
	void Toggle( float side )
	{
		bool opening = Side == 0f;
		Side = opening ? side : 0f;
		Sound( opening ? OpenSound : CloseSound );
	}

	[Rpc.Broadcast]
	void Sound( string soundEvent )
	{
		var path = GameMount.Current?.EventSample( soundEvent );
		if ( path is null ) return;
		var file = SoundFile.Load( path );
		if ( !file.IsValid() ) return;
		var handle = Sandbox.Sound.PlayFile( file, 0.9f, 1f );
		if ( handle.IsValid() ) handle.Position = WorldPosition;
	}
}
