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

	/// <summary>
	/// Where the game's effect pours something that lands (oil), it leaves a pool there, the picture of its layer
	/// laid on the ground, spreading while the hole runs. The pool is found below the hole, a little out from it.
	/// </summary>
	static void Pool( GameObject container, Vector3 at, Vector3 outward, string effect, float seconds )
	{
		if ( EffectPlayer.Landing( effect ) is not { } pool ) return;

		var start = at + outward.WithZ( 0f ).Normal * 12f;
		var ground = container.Scene.Trace.Ray( start, start + Vector3.Down * 600f ).IgnoreGameObjectHierarchy( container ).IgnoreDynamic().Run();
		if ( !ground.Hit ) return;

		var go = new GameObject( true, "Pool" );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		go.WorldPosition = ground.HitPosition + ground.Normal;
		go.WorldRotation = Rotation.LookAt( -ground.Normal );
		if ( ground.GameObject.IsValid() ) go.SetParent( ground.GameObject, true );

		var decal = go.Components.Create<Decal>();
		decal.Decals = new List<DecalDefinition> { new DecalDefinition { ColorTexture = pool.Picture, Tint = pool.Tint, Width = 1f, Height = 1f } };
		decal.Rotation = Random.Shared.Float( 0f, 360f );
		// A pool stays a good while after the last drop, as the game's slick lasts after its stream stops.
		decal.LifeTime = seconds + MathF.Max( pool.Life, 15f ) * 4f;
		decal.Transient = true;

		// It spreads from a drop to as wide as the stream feeds it: the game lays down slick after slick, each this size.
		var spread = go.AddComponent<Spreading>();
		spread.Largest = pool.Size * GameMount.Scale * Math.Clamp( seconds / 6f, 1.5f, 3f );
		spread.Seconds = MathF.Max( seconds, 1f );
	}

	/// <summary>Grows a pool's decal from nothing to its full size.</summary>
	public sealed class Spreading : Component
	{
		public float Largest = 30f, Seconds = 5f;
		TimeSince _since;

		protected override void OnStart() => _since = 0;

		protected override void OnUpdate()
		{
			var decal = Components.Get<Decal>();
			if ( decal is null ) return;
			float done = Math.Clamp( _since / Seconds, 0f, 1f );
			decal.Scale = Largest * MathF.Sqrt( MathF.Max( done, 0.02f ) );
			if ( done >= 1f ) Enabled = false;
		}
	}

	[Rpc.Broadcast]
	static void Spray( GameObject container, Vector3 at, Vector3 outward, string effect, float seconds )
	{
		if ( !container.IsValid() || Application.IsDedicatedServer || string.IsNullOrEmpty( effect ) ) return;
		EffectPlayer.Play( effect, at, Rotation.LookAt( outward ), container, false, seconds + 0.5f, 1f, seconds );
		Pool( container, at, outward, effect, seconds );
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
