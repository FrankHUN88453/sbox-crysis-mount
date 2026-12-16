using System;
using System.Collections.Generic;
using Sandbox;
using CrysisMount.Effects;

namespace CrysisMount.Items;

/// <summary>
/// A container under pressure: a hole in it lets out a jet that pushes it about until the pressure is spent.
/// How many holes it can take, how hard each jet pushes, how long it lasts and what it looks like come from
/// the game's description of the object.
/// </summary>
[Title( "Leaky Container" ), Category( "Crysis Mount" ), Icon( "water_drop" )]
public sealed class Leaky : Component
{
	[Property] public int MaxLeaks { get; set; } = 4;
	[Property] public float Push { get; set; } = 80f;
	[Property] public float Seconds { get; set; } = 3f;
	[Property] public string Effect { get; set; } = "";

	readonly List<(Vector3 Local, Vector3 Out, TimeUntil Ends)> _leaks = new();
	int _made;

	/// <summary>A hit that goes through: start a jet there, if the container can take another hole.</summary>
	public void Hole( Vector3 at, Vector3 from )
	{
		if ( IsProxy || _made >= MaxLeaks ) return;
		_made++;

		var outward = ( at - WorldPosition ).Normal;
		if ( outward.LengthSquared < 0.5f ) outward = ( from - at ).Normal;
		_leaks.Add( (WorldTransform.PointToLocal( at ), WorldTransform.NormalToLocal( outward ), Seconds) );
		Spray( GameObject, at, outward, Effect, Seconds );
	}

	[Rpc.Broadcast]
	static void Spray( GameObject container, Vector3 at, Vector3 outward, string effect, float seconds )
	{
		if ( !container.IsValid() || Application.IsDedicatedServer || string.IsNullOrEmpty( effect ) ) return;
		EffectPlayer.Play( effect, at, Rotation.LookAt( outward ), container, false, seconds + 0.5f, 1f, seconds );
	}

	protected override void OnFixedUpdate()
	{
		if ( IsProxy || _leaks.Count == 0 ) return;

		var body = Components.Get<Rigidbody>();
		for ( int i = _leaks.Count - 1; i >= 0; i-- )
		{
			var leak = _leaks[i];
			if ( leak.Ends )
			{
				_leaks.RemoveAt( i );
				continue;
			}

			// The jet goes out one way and the container the other, pushed at the hole so it spins as well as slides.
			if ( !body.IsValid() || !body.MotionEnabled ) continue;
			var at = WorldTransform.PointToWorld( leak.Local );
			var push = -WorldTransform.NormalToWorld( leak.Out ) * Push * GameMount.Scale * Time.Delta;
			body.ApplyImpulseAt( at, push );
		}
	}
}
