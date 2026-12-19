using System;
using System.Collections.Generic;
using Sandbox;

namespace CrysisMount.Characters;

/// <summary>
/// Footsteps for everyone who walks, suit or none: each step is what the game's own table plays for a footstep on that
/// ground, its sound and, in sand or dirt, its puff and print. The steps are timed by the distance walked, as the figure
/// the engine times its own by may be hidden (under the suit) or have none for the game's grounds.
/// </summary>
public sealed class Footsteps : GameObjectSystem
{
	sealed class Walker
	{
		public Vector3 Last;
		public float Walked;
		public bool Left;
		public bool HadEngineSteps;
	}

	readonly Dictionary<PlayerController, Walker> _walkers = new();

	/// <summary>Off, the engine's own footsteps are left alone.</summary>
	public static bool Enabled { get; set; } = true;

	public Footsteps( Scene scene ) : base( scene )
	{
		Listen( Stage.FinishUpdate, 10, Step, "Crysis footsteps" );
	}

	void Step()
	{
		if ( !Enabled || GameMount.Current is null || Application.IsDedicatedServer ) return;

		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( !_walkers.TryGetValue( player, out var walker ) )
			{
				walker = new Walker { Last = player.WorldPosition, HadEngineSteps = player.EnableFootstepSounds };
				_walkers[player] = walker;
			}

			// The engine's own steps stay off, so none are heard twice.
			if ( player.EnableFootstepSounds ) player.EnableFootstepSounds = false;

			var at = player.WorldPosition;
			float moved = ( at - walker.Last ).WithZ( 0f ).Length;
			walker.Last = at;
			if ( !player.IsOnGround || moved > 200f ) { walker.Walked = 0f; continue; }

			float speed = moved / MathF.Max( Time.Delta, 0.001f );
			if ( speed < 30f ) continue;
			walker.Walked += moved;

			// A longer stride the faster, as a run covers more ground each step.
			float stride = Math.Clamp( 38f + speed * 0.12f, 40f, 90f );
			if ( walker.Walked < stride ) continue;
			walker.Walked = 0f;
			walker.Left = !walker.Left;

			var foot = at + player.WorldRotation.Right * ( walker.Left ? -6f : 6f ) + Vector3.Up * 8f;
			var ground = Scene.Trace.Ray( foot, foot + Vector3.Down * 40f ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
			if ( !ground.Hit ) continue;

			Effects.MaterialEffects.PlayHit( "footstep", ground.Surface?.ResourceName ?? "default", ground.HitPosition, ground.Normal, ground.GameObject );
		}

		// Those who have left are forgotten.
		if ( _walkers.Count > 0 )
		{
			List<PlayerController> gone = null;
			foreach ( var key in _walkers.Keys ) if ( !key.IsValid() ) ( gone ??= new() ).Add( key );
			if ( gone is not null ) foreach ( var key in gone ) _walkers.Remove( key );
		}
	}
}
